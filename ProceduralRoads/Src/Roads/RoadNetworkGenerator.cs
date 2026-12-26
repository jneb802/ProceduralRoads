using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Orchestrates road network generation after POI locations are known.
/// </summary>
public static partial class RoadNetworkGenerator
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;
    public static bool IsGenerating => RoadLifecycleManager.IsGenerating;
    
    /// <summary>The priority of a boss: the top tier of <see cref="LocationPriorities"/>, and a required destination.</summary>
    private const int BossPriority = 100;

    /// <summary>Whether a location is a boss (the only names at <see cref="BossPriority"/>).</summary>
    internal static bool IsBossLocation(string name) => LocationPriorities.TryGetValue(name, out int priority) && priority == BossPriority;

    // Destination priorities for the vanilla locations reviewed on Valheim 1.0.12.
    private static readonly Dictionary<string, int> LocationPriorities = new()
    {
        { "Bonemass", BossPriority },
        { "Dragonqueen", BossPriority },
        { "Eikthyrnir", BossPriority },
        { "GDKing", BossPriority },
        { "GoblinKing", BossPriority },
        { "Mistlands_DvergrBossEntrance1", BossPriority },

        { "Crypt2", 80 },
        { "Crypt3", 80 },
        { "Crypt4", 80 },
        { "Hildir_cave", 80 },
        { "Hildir_crypt", 80 },
        { "Hildir_plainsfortress", 80 },
        { "Mistlands_DvergrTownEntrance1", 80 },
        { "Mistlands_DvergrTownEntrance2", 80 },
        { "MountainCave02", 80 },
        { "SunkenCrypt4", 80 },

        { "Mistlands_Harbour1", 70 },

        { "GoblinCamp2", 60 },
        { "GoblinCamp2_1", 60 },
        { "WoodVillage1", 60 },
        { "WoodVillage2", 60 },

        { "WoodFarm1", 55 },

        { "Mistlands_GuardTower1_new", 50 },
        { "Mistlands_GuardTower2_new", 50 },
        { "Mistlands_GuardTower3_new", 50 },
        { "Mistlands_Lighthouse1_new", 50 },

        { "Mistlands_Excavation1", 45 },
        { "Mistlands_Excavation2", 45 },

        { "BearCave", 40 },
        { "StoneTower1", 40 },
        { "StoneTower3", 40 },
        { "TrollCave02", 40 },

        { "GoblinHut01", 35 },
        { "GoblinHut02", 35 },
        { "GoblinHut03", 35 },

        { "AbandonedLogCabin02", 30 },
        { "AbandonedLogCabin03", 30 },
        { "AbandonedLogCabin04", 30 },
        { "Mistlands_Excavation3", 30 },
        { "Mistlands_GuardTower1_ruined_new", 30 },
        { "Mistlands_GuardTower1_ruined_new2", 30 },
        { "Mistlands_GuardTower3_ruined_new", 30 },
        { "MountainWell1", 30 },
        { "Ruin1", 30 },
        { "Ruin2", 30 },
        { "Ruin3", 30 },
        { "StoneHouse3", 30 },
        { "StoneHouse4", 30 },
        { "StoneTowerRuins03", 30 },
        { "StoneTowerRuins04", 30 },
        { "StoneTowerRuins05", 30 },
        { "StoneTowerRuins05_leet", 30 },
        { "StoneTowerRuins07", 30 },
        { "StoneTowerRuins08", 30 },
        { "StoneTowerRuins09", 30 },
        { "StoneTowerRuins10", 30 },

        { "CombatRuin01", 25 },
        { "StoneHenge1", 25 },
        { "StoneHenge2", 25 },
        { "StoneHenge3", 25 },
        { "StoneHenge4", 25 },
        { "StoneHenge5", 25 },
        { "SwampRuin1", 25 },
        { "SwampRuin2", 25 },
    };
    
    private const int DefaultPriority = 20;
    /// <summary>Selection weight of a custom location (named by config or API).</summary>
    private const int CustomLocationPriority = 80;


    /// <summary>
    /// Location names explicitly registered via the mod API.
    /// </summary>
    private static readonly HashSet<string> RegisteredLocationNames = new HashSet<string>();

    #region Location Registration API

    /// <summary>
    /// Register a location name for road generation.
    /// Call this from other mods to include custom locations in the road network.
    /// </summary>
    public static void RegisterLocation(string locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName))
            return;
        
        string trimmed = locationName.Trim();
        if (DeferWhileGenerating(trimmed, true)) return;
        if (RegisteredLocationNames.Add(trimmed))
        {
            Log.LogDebug($"Registered location for roads: {trimmed}");
        }
    }

    /// <summary>
    /// Unregister a location name from road generation.
    /// </summary>
    public static void UnregisterLocation(string locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName))
            return;
        
        string trimmed = locationName.Trim();
        if (DeferWhileGenerating(trimmed, false)) return;
        if (RegisteredLocationNames.Remove(trimmed))
        {
            Log.LogDebug($"Unregistered location from roads: {trimmed}");
        }
    }

    /// <summary>Registrations asked for while a generation runs: its island workers read the
    /// registered names, so the set cannot change under them. Another mod registering from a
    /// world-load hook now overlaps the asynchronous initial generation; it is applied when the
    /// generation ends (it takes effect from the next generation), never refused. So too while a staged queue holds its run
    /// (StagedIslands.Holds: its background islands' workers read them): applied once it lets go.</summary>
    private static readonly List<(string name, bool add)> m_pendingRegistrations = new();

    private static bool DeferWhileGenerating(string name, bool add)
    {
        if (!IsGenerating && !StagedIslands.Holds) return false;
        lock (m_pendingRegistrations) m_pendingRegistrations.Add((name, add));
        Log.LogDebug($"Road location {(add ? "registration" : "removal")} of {name} queued until road generation ends");
        return true;
    }

    /// <summary>Apply registrations queued while a generation ran. Called as it ends, and as a staged queue lets go (one still
    /// holding queues them again, in order).</summary>
    internal static void ApplyPendingRegistrations()
    {
        (string name, bool add)[] pending;
        lock (m_pendingRegistrations) { pending = m_pendingRegistrations.ToArray(); m_pendingRegistrations.Clear(); }
        foreach (var (name, add) in pending)
            if (add) RegisterLocation(name); else UnregisterLocation(name);
    }

    /// <summary>
    /// Get all currently registered location names: the API's, and those the config names (custom and required), as the
    /// next generation reads them. An entry another mod calls on the main thread, so it reads the config as a game entry does.
    /// </summary>
    public static IReadOnlyCollection<string> GetRegisteredLocations()
    {
        var rules = RoadRules.FromConfig();
        return RegisteredLocationNames.Union(rules.CustomLocations.Names).Union(rules.RequiredLocations.Names).ToArray();
    }

    #endregion


    private static bool m_roadsGenerated = false;
    private static bool m_locationsReady = false;
    private static bool m_roadsLoadedFromZDO = false;
    /// <summary>The network in memory is not the saved one: generated this session, or appended to. Saved in full
    /// (<see cref="SaveGlobalRoadData"/>); a loaded, unchanged network saves only its bridge zones.</summary>
    private static bool m_networkDirty = false;
    /// <summary>A client: the network in memory is the one the server sent (RoadNetworkSync), read only.</summary>
    private static bool m_networkReceived = false;
    private static RoadPathfinder? m_pathfinder;
    // Islands are isolated networks, so they are built on worker threads. A
    // pathfinder holds a terrain cache and LastPathCost, so each thread needs
    // its own; Finder hands out the calling thread's.
    private static System.Threading.ThreadLocal<RoadPathfinder?>? m_threadPathfinders;
    private static RoadPathfinder? Finder
    {
        get
        {
            if (t_finder != null) return t_finder;
            var finders = m_threadPathfinders;
            if (finders == null) return m_pathfinder;
            RoadPathfinder? f = finders.Value;
            if (f == null && s_newThreadFinder != null) finders.Value = f = s_newThreadFinder();
            return f;
        }
    }
    private static RoadPathfinder? ExistingFinder =>
        t_finder ?? (m_threadPathfinders != null ? (m_threadPathfinders.IsValueCreated ? m_threadPathfinders.Value : null) : m_pathfinder);
    /// <summary>The rules of the search on this thread (<see cref="Finder"/>), or null where none runs (RoadRules.OfNetwork).</summary>
    internal static RoadRules? SearchRules => ExistingFinder?.Rules ?? m_generationRules;
    /// <summary>The search a road planned outside generation is planned with on this thread (<see cref="PlanningWith"/>).</summary>
    [System.ThreadStatic] private static RoadPathfinder? t_finder;
    /// <summary>Where a road planned outside generation is handed over instead of stored (<see cref="PlanningWith"/>): the
    /// road the generator plans (GenerateRoad, with every search again it makes) is captured as it would be stored.</summary>
    [System.ThreadStatic] private static RoadCapture? t_capture;

    /// <summary>
    /// Plan roads on this thread as the generator plans them, outside generation and storing nothing: with
    /// <paramref name="finder"/>, each road GenerateRoad would store captured into <paramref name="capture"/> instead (a
    /// manual road stores it in its one append), and every refusal noted there. Until disposed. The staircases onto placed
    /// locations' landings a generation found it could not lay (<see cref="m_entryStairsFailed"/>, <see cref="m_entryStairsTried"/>)
    /// are its own memo, for the network it was planning: forgotten here, so a road planned on the network as it is now lays
    /// them out afresh. Never while a generation runs (its workers read that memo): a manual road is refused then.
    /// </summary>
    internal static IDisposable PlanningWith(RoadPathfinder finder, RoadCapture capture)
    {
        if (RoadLifecycleManager.IsGenerating) throw new InvalidOperationException("A road is planned outside generation only while none runs.");
        m_entryStairsFailed.Clear();
        m_entryStairsTried.Clear();
        var (finderBefore, captureBefore) = (t_finder, t_capture);
        (t_finder, t_capture) = (finder, capture);
        return new Restore(() => (t_finder, t_capture) = (finderBefore, captureBefore));
    }

    private sealed class Restore : IDisposable
    {
        private Action? m_restore;
        public Restore(Action restore) => m_restore = restore;
        public void Dispose() { m_restore?.Invoke(); m_restore = null; }
    }

    /// <summary>What a road's planning outside generation tried (<see cref="PlanningWith"/>): each refusal, why and where
    /// (where it says), and the road planned, as it would be stored.</summary>
    internal sealed class RoadCapture
    {
        public readonly List<(string why, Vector2? at)> Refusals = new();
        /// <summary>The zones the network goes round that a refused road would have written into
        /// (<see cref="Refusal.Zones"/>, of every <see cref="ProtectedZoneRefusal"/>).</summary>
        public readonly HashSet<Vector2s> Protected = new();
        public PlannedRoad? Road;
        /// <summary>The refusals (by their index in <see cref="Refusals"/>) of a road whose search found no route on its whole budget
        /// (RoadPathfinder.LastSearchRanOut, that search's result): what a manual road's refusal says a bigger budget may find
        /// (ManualRoads.ConnectRefusal).</summary>
        public readonly HashSet<int> RanOut = new();
        public void Refused(string why, Vector2? at, bool ranOut = false)
        {
            if (ranOut) RanOut.Add(Refusals.Count);
            Refusals.Add((why, at));
        }
    }

    /// <summary>A road as the generator planned it (GenerateRoadCore), before anything of it is stored.</summary>
    internal sealed class PlannedRoad
    {
        public Vector2 StartCenter, EndCenter;
        public List<Vector2> Path = new();
        public List<RoadSpatialGrid.PlannedPath> Plans = new();
        public List<RoadCrossing> Crossings = new();
        /// <summary>The crossings its ridges are judged from (Ridges: its own viaducts) where its pieces are judged apart from
        /// them (a staircase's end floor, RoadStairRuns.RoadOnto, judged with no crossing of its own); null: <see cref="Crossings"/>.</summary>
        public IReadOnlyList<RoadCrossing>? RidgeCrossings;
        /// <summary>What it lays at its ends that its staircases do not tell, read along its line by its ridge judge with what they
        /// do (LaidAtEnds.Lines): the start pad of a staircase whose end floor it is carried onto (RoadStairRuns.RoadOnto), its
        /// staircase not among its own.</summary>
        public IReadOnlyList<RoadRidges.AtEnd>? AtEnds;
        /// <summary>The staircases its search bought (some already laid, <see cref="RoadStairSpan.Existing"/>), and those
        /// laid at its locations' ends.</summary>
        public List<RoadStairSpan> Stairs = new();
        /// <summary>Its ways onto placed locations' landings (<see cref="PlanEntry"/>).</summary>
        public List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)> Entries = new();
        /// <summary>The rung of the arrival ladder it arrives at each of its placed locations on (<see cref="PlanArrival"/>), for the
        /// log: recorded once it is committed, with what it laid (EntranceArrivals.Laid, EntranceArrivals.Ring).</summary>
        public List<(PlacedLocation placedLocation, string rung)> Rungs = new();
        /// <summary>Its ends carried on into their locations (<see cref="CarryOnToEdges"/>).</summary>
        public List<RoadSpatialGrid.PlannedPath> Carried = new();
        /// <summary>Its ends arriving at their locations as road: ways into them once it is committed (LocationWaysIn.Record).</summary>
        public List<(Vector2 location, LocationWaysIn.Way way)> WaysIn = new();
        /// <summary>The landing it is laid onto a staircase's flight with (<see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2, out RoadStairRuns.FlightLanding?, bool, RoadStairRuns.FlightLanding?)"/>), or null.</summary>
        public RoadStairRuns.FlightLanding? Landing;
        /// <summary>What it writes as its refusals read it (<see cref="RoadRefusal"/>): what its commit stores.</summary>
        public WrittenRoad? Written;
        /// <summary>Its ends at its locations, as its location ends were planned (<see cref="PlanLocationEnds"/>); none for a road known
        /// with no location ends (a marked manual road, a staircase's end floor): its location ends' refusals then have nothing to
        /// judge.</summary>
        public LocationEndContext Ends = LocationEndContext.None;
    }

    /// <summary>
    /// A road's ends at its locations, as generation plans them (<see cref="PlanLocationEnds"/>) and the one list judges them
    /// (<see cref="LocationEndRefusal"/>): the radius asked of each location (0: no location), whether each end is at its location (not
    /// moved to a junction), the placed location there (placed first), the road's width, the keep-out edges a way onto a landing
    /// reads its far end at. Generation and its approach trials plan the same ways onto placed locations' landings.
    /// <see cref="NoEntry"/>: why no way onto each end's
    /// landing was laid, where none was.
    /// </summary>
    internal sealed class LocationEndContext
    {
        public static readonly LocationEndContext None = new(0f, 0f, false, false, null, null, RoadConstants.RoadWidth, 0f, 0f);
        public readonly float StartRadius, EndRadius, Width, StartEdge, EndEdge;
        public readonly bool StartAtLocation, EndAtLocation;
        public readonly PlacedLocation? StartLocation, EndLocation;
        public readonly string?[] NoEntry = new string?[2];
        /// <summary>The meeting with the network as its location ends were planned, before its approaches and their landed ends
        /// changed it (<see cref="PlanLocationEnds"/>: MeetingRefusal, with a landing on a flight where one fits): whether asked,
        /// and why refused and where. Judged among its location ends in that order (<see cref="LocationEndRefusal"/>); the road as
        /// finished meets the network again in the list's own location.</summary>
        public bool MeetingAsked;
        public string? MeetingRefused;
        public Vector2 MeetingAt;
        /// <summary>Whether its plans changed after that meeting was asked (a landing laid onto a flight,
        /// LandOnTheFlight): only then is the road as finished met again.</summary>
        public bool ChangedSinceMeeting;
        /// <summary>An end arriving as another way into its location does, found before the way onto a placed location's
        /// landing at its other end was planned (<see cref="PlanLocationEnds"/>, <see cref="DuplicateEndRefusal"/>): the one
        /// list's first (<see cref="LocationEndRefusal"/>). Null where none.</summary>
        public Refusal? Duplicate;
        /// <summary>Whether its location ends are counted and said (generation's road), or not (an approach trial).</summary>
        public bool Tally;
        public LocationEndContext(float startRadius, float endRadius, bool startAtLocation, bool endAtLocation, PlacedLocation? startLocation, PlacedLocation? endLocation,
            float width, float startEdge, float endEdge)
        {
            (StartRadius, EndRadius, StartAtLocation, EndAtLocation, StartLocation, EndLocation) = (startRadius, endRadius, startAtLocation, endAtLocation, startLocation, endLocation);
            (Width, StartEdge, EndEdge) = (width, startEdge, endEdge);
        }

        /// <summary>Whether the road has location ends at all (not <see cref="None"/>): generation's road and an approach trial.</summary>
        public bool Any => !ReferenceEquals(this, None);

    }

    /// <summary>
    /// A planned road's location ends (<paramref name="road"/>'s <see cref="PlannedRoad.Ends"/>), as generation lays them and an
    /// approach trial plans them (<see cref="PlanFromPath"/>), into <paramref name="road"/>: its ways onto placed locations'
    /// landings (<see cref="PlanEntry"/>, where planned), the landing it lands on a staircase's flight with
    /// (<paramref name="landOnFlight"/>: MeetingRefusal, LandOnTheFlight),
    /// and its ends carried on into their locations (<see cref="CarryOnToEdges"/>). Plans only: whether the road may be built so is
    /// the one list's (<see cref="RoadRefusal"/>, <see cref="LocationEndRefusal"/> first); where a step finds it may not, the
    /// rest is not planned. <paramref name="tally"/>: counted and said (generation's road, not a trial).
    /// </summary>
    internal static void PlanLocationEnds(PlannedRoad road, string? label, bool tally, bool landOnFlight, RoadRules rules)
    {
        LocationEndContext ctx = road.Ends;
        ctx.Tally = tally;
        List<Vector2> path = road.Path;
        List<RoadSpatialGrid.PlannedPath> plans = road.Plans;
        List<RoadStairSpan> stairs = road.Stairs;
        var entries = road.Entries;
        bool said = tally && RoadsLog;
        road.Rungs.Clear();
        if (ctx.Any)
            foreach (var (placedLocation, atStart, atLocation) in new[] { (ctx.StartLocation, true, ctx.StartAtLocation), (ctx.EndLocation, false, ctx.EndAtLocation) })
            {
                if (placedLocation == null || !atLocation) continue;
                if (atStart && t_reverseJoin is ReverseJoinContext rev && rev.IsLandingTier && ReferenceEquals(rev.Placed, placedLocation))
                {
                    PlacedLocationShape target = rev.ChosenShape ?? placedLocation.Shape;
                    string? revWhy = ReverseLandingRefusal(road, placedLocation, target, ctx.Width);
                    if (revWhy == null)
                    {
                        string revRung = rev.Tier switch
                        {
                            ReverseLegTier.Entrance => "reverse-door",
                            ReverseLegTier.LandingNearEntrance => "reverse-near",
                            _ => "reverse-landing",
                        };
                        if (said) road.Rungs.Add((placedLocation, revRung));
                        entries.Add((placedLocation, null, null, new EntranceArrivals.Arrival(target, "")));
                        continue;
                    }
                    ctx.NoEntry[0] = revWhy;
                    return;
                }
                // The other end arriving as another way into its location does (DuplicateEndRefusal), where its way in waits on
                // nothing this end lays (not a placed location still to be entered: its own way in comes after): refused before
                // this end's way onto its landing is searched, on the plans as they stand, so a road the one list drops anyway
                // searches no approach. The one list says it first (LocationEndRefusal).
                if (path.Count > 1 && !(atStart && ctx.EndLocation != null && ctx.EndAtLocation)
                    && DuplicateEndRefusal(road, !atStart, rules) is Refusal duplicate)
                {
                    ctx.Duplicate = duplicate;
                    if (said)
                        Log.LogDebug(FormattableString.Invariant($"[WAYIN] road {label}: {placedLocation.Record.Prefab} at ({placedLocation.Centre.x:F1}, {placedLocation.Centre.y:F1}) not tried: its other end {duplicate.Reason} at ({duplicate.At.x:F1}, {duplicate.At.y:F1})"));
                    return;
                }
                // The ground the road's other end was planned to meet (FarGround).
                float? farGround = FarGround(road, atStart);
                bool entered = PlanArrival(road, placedLocation, atStart, farGround, out var entryRoad, out var entryStairs, out string noEntry,
                    out EntranceArrivals.Arrival? arrival, out string rung, out string refusedBefore, rules);
                if (said) road.Rungs.Add((placedLocation, rung));
                // Every way-in refusal met before the rung taken, each road's own (the [ENTRANCE] line prints the laid road's).
                if (said && refusedBefore != "")
                    Log.LogDebug(FormattableString.Invariant($"[WAYIN] road {label}: {placedLocation.Record.Prefab} at ({placedLocation.Centre.x:F1}, {placedLocation.Centre.y:F1}) arrived {rung}{RingOffText(road, placedLocation, atStart, rung, rules)}; refused before: {refusedBefore}"));
                if (entered)
                {
                    entries.Add((placedLocation, entryRoad, entryStairs, arrival));
                    if (said) m_locationApproaches.AddOrUpdate(entryRoad != null ? "placed first: road onto its landing"
                        : entryStairs != null ? "placed first: staircase onto its landing"
                        : "placed first: ended where its staircase onto its landing would start, " + RoadStairRuns.UnderAPlayerRefusal
                          // The ladder's last resort, nearby past ReachRise (PlacedLocationShape.ArrivesNearby), counted apart.
                          + (RoadEnd(atStart, path, plans, stairs, road.Crossings) is var (e, h, _) && !(arrival?.Target ?? placedLocation.Shape).Arrives(e, h)
                              ? ", over ReachRise off its landing" : ""), 1, (_, n) => n + 1);
                    continue;
                }
                ctx.NoEntry[atStart ? 0 : 1] = noEntry;
                if (NoWayOntoTheLanding(road, placedLocation, atStart, rules) is Refusal)
                {
                    if (said && !(noEntry.Contains(RoadStairRuns.BesideAnApproach) && WayInRefused(placedLocation.Centre, atStart, plans, rules) != null))
                    {
                        m_locationApproaches.AddOrUpdate("placed first: refused", 1, (_, n) => n + 1);
                        Log.LogDebug($"Road {label ?? "(again without stairs)"}: no way onto the landing of the location at {placedLocation.Centre}: {noEntry}");
                    }
                    return;
                }
                if (said)
                {
                    System.Threading.Interlocked.Increment(ref m_closeEnds);
                    m_locationApproaches.AddOrUpdate("placed first: kept at its ring outside the mountains", 1, (_, n) => n + 1);
                    Log.LogDebug($"Road {label ?? "(again without stairs)"}: no road onto the landing of the location at {placedLocation.Centre}, kept at its ring: {noEntry}");
                }
            }
        // No road crosses another, nor runs beside one at its height, nor on a staircase's flight but onto a landing level
        // with the row it reaches (MeetingRefusal): the landing it is laid with.
        ctx.MeetingRefused = MeetingRefusal(plans, out ctx.MeetingAt, out RoadStairRuns.FlightLanding? landing, landOnFlight, rules);
        ctx.MeetingAsked = true;
        if (ctx.MeetingRefused != null) return;
        if (landing != null) { LandOnTheFlight(plans, landing); road.Landing = landing; }
        ctx.ChangedSinceMeeting = landing != null;
        // Arriving level with a location that has no flat nor landing, carried on from its ring to the location's edge (CarryOnToEdge).
        road.Carried = CarryOnToEdges(path, plans, stairs, road.Crossings, ctx.Width, road.StartCenter, ctx.StartRadius, road.EndCenter, ctx.EndRadius,
            ctx.StartAtLocation && ctx.StartLocation == null, ctx.EndAtLocation && ctx.EndLocation == null, rules);
    }

    /// <summary>Why the one list refuses a road for its own shape (<see cref="ShapeRefusal"/>) as it is planned
    /// (<paramref name="plans"/>), whatever is laid at its ends: no staircase onto a placed location is searched from a start whose road is refused so
    /// (PlanEntryTo, FromItsGround). Null where it does not.</summary>
    private static Refusal? ShapeRefusedFirst(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs, RoadRules rules) =>
        ShapeRefusal(plans, Array.Empty<RoadSpatialGrid.PlannedPath>(), crossings, null, LinesAtEnds(plans, crossings, stairs, rules), rules, walk: false);

    /// <summary>The ground the other end of <paramref name="road"/> (its end where <paramref name="atStart"/>, else its start) was
    /// planned to meet (PlanFromPath), held there where a staircase onto a Location at this end starts from its road on its ground
    /// and the road is planned again (FromItsGround: <see cref="PlanEntry"/>): at a Location, its
    /// approach ground; where a way onto its own location's landing was laid already, the height it was laid from; else none.</summary>
    private static float? FarGround(PlannedRoad road, bool atStart)
    {
        LocationEndContext ctx = road.Ends;
        List<Vector2> path = road.Path;
        List<RoadSpatialGrid.PlannedPath> plans = road.Plans;
        return road.Entries.Count > 0 ? (atStart ? plans[plans.Count - 1].Heights[plans[plans.Count - 1].Heights.Count - 1] : plans[0].Heights[0])
            : atStart ? (ctx.EndAtLocation ? ApproachGround(path[path.Count - 1], road.EndCenter, ctx.EndEdge) : null)
            : ctx.StartAtLocation ? ApproachGround(path[0], road.StartCenter, ctx.StartEdge) : null;
    }

    /// <summary>Why a planned road may not be built for no way onto a placed location's landing.</summary>
    internal const string NoWayOntoLandingRefusal = "no way onto a placed location's landing";

    /// <summary>Why a road kept at a location's ring may not be built: its end is too far off the landing's level.</summary>
    internal const string RingLevelRefusal = "ring end off its landing level";

    /// <summary>
    /// Why a road may not end at <paramref name="placedLocation"/>, a placed location, at its start or end, where no way onto its landing was
    /// laid (<see cref="PlanEntry"/>): its staircase there refused at every aim as another way into the location has
    /// (RoadStairRuns.BesideAnApproach), it is a duplicate of that way in (<see cref="WayInRefused"/>), dropped (<see cref="GenerateRoad"/>); else, but
    /// at a location entered at its ring from the side it is entered from (<see cref="RingEnterable"/>,
    /// PlacedLocation.OnEntranceSide), it does not reach it. Null where it may.
    /// </summary>
    private static Refusal? NoWayOntoTheLanding(PlannedRoad road, PlacedLocation placedLocation, bool atStart, RoadRules rules)
    {
        Vector2 end = road.Path[atStart ? 0 : road.Path.Count - 1];
        string noEntry = road.Ends.NoEntry[atStart ? 0 : 1] ?? "";
        // A join's first pass (RoadOntoAnEntranceOnly), a reversed join's landing tiers (Tiers 1-3), or a Tier 4/5 join
        // on a !RingEnterable / OwnLandingOnly location: must land on its target, never silently kept at the ring.
        if (RoadOntoAnEntranceOnly(placedLocation) || RingRequiresLandingFor(placedLocation)
            || (atStart && t_reverseJoin is { IsLandingTier: true } or { RingRequiresLanding: true }))
            return new Refusal(NoWayOntoLandingRefusal, end);
        if (noEntry.Contains(RoadStairRuns.BesideAnApproach) && WayInRefused(placedLocation.Centre, atStart, road.Plans, rules) is Vector2 onItsRoad)
            return new Refusal(BesideItsApproachRefusal, end) { ReEnd = (placedLocation.Centre, onItsRoad) };
        if (RingEnterable(placedLocation, rules) && placedLocation.OnEntranceSide(end))
        {
            return RoadEnd(atStart, road.Path, road.Plans, road.Stairs, road.Crossings) is { } arrival
                && !RingLevel(placedLocation.Centre, atStart ? road.Ends.StartRadius : road.Ends.EndRadius, arrival.end, arrival.height, rules)
                ? new Refusal(RingLevelRefusal, end) : null;
        }
        return new Refusal(NoWayOntoLandingRefusal, end);
    }

    /// <summary>
    /// Why a road may not be built for its ends at its locations (<see cref="PlannedRoad.Ends"/>), and where: the first of the
    /// one list (<see cref="RoadRefusal"/>), in the order generation plans its location ends. An end that duplicates a way in,
    /// found before its other end's way onto a placed location's landing was planned (<see cref="LocationEndContext.Duplicate"/>);
    /// no way onto a placed location's landing (<see cref="NoWayOntoTheLanding"/>); crossing or running beside another road, or on a staircase's flight
    /// where no landing was laid with it (MeetingRefusal); arriving at its location the way another way into it does
    /// (<see cref="ReEndOnAWayIn"/>: a duplicate, <see cref="Refusal.ReEnd"/>); an end not level with its location and no
    /// staircase onto it (<see cref="EndNotLevel"/>). A road with no location ends (<see cref="LocationEndContext.None"/>: a marked
    /// manual road, a staircase's end floor) has none of these, and meets the network at its location in the list's own order.
    /// </summary>
    private static Refusal? LocationEndRefusal(PlannedRoad road, RoadRules rules)
    {
        LocationEndContext ctx = road.Ends;
        List<Vector2> path = road.Path;
        List<RoadSpatialGrid.PlannedPath> plans = road.Plans;
        bool Entered(PlacedLocation? placedLocation) => placedLocation != null && road.Entries.Exists(e => e.placedLocation == placedLocation);
        // A duplicate found before its other end's way onto a landing was planned (PlanLocationEnds): first.
        if (ctx.Duplicate != null) return ctx.Duplicate;
        if (ctx.Any && path.Count > 1)
            foreach (var (placedLocation, atStart, atLocation) in new[] { (ctx.StartLocation, true, ctx.StartAtLocation), (ctx.EndLocation, false, ctx.EndAtLocation) })
                if (placedLocation != null && atLocation && !Entered(placedLocation) && NoWayOntoTheLanding(road, placedLocation, atStart, rules) is Refusal noWay)
                    return noWay;
        // A road with location ends meets the network among them, in generation's order; one with none, in the list's own.
        if (!ctx.Any) return null;
        // The meeting as its location ends were planned, before its approaches: then the duplicate and the level, as generation
        // judged them, so a road arriving as another way in is still dropped.
        string? planned = ctx.MeetingAsked ? ctx.MeetingRefused : MeetingRefusal(plans, out ctx.MeetingAt, out _, landOnFlight: false, rules, laidWith: road.Landing);
        if (planned != null) return new Refusal(planned, ctx.MeetingAt);
        if (path.Count < 2) return null;
        // A location has one way in up a face (LocationWaysIn, the one owner): an end arriving at its location the way another way into
        // it does, by staircase or as road, is a duplicate, dropped (the island's start too, WayEnd).
        foreach (bool atStart in new[] { true, false })
            if (DuplicateEndRefusal(road, atStart, rules) is Refusal duplicate) return duplicate;
        // A road whose end at its location does not arrive level with it, and from which no approach staircase onto it can be
        // laid, does not reach it: refused, even at the cost of a POI; the planner tries its other candidates. A placed
        // location's end is judged where no way onto its landing was laid (kept at its ring outside the Mountains).
        if (EndNotLevel(path, plans, road.Stairs, road.StartCenter, ctx.StartRadius, road.EndCenter, ctx.EndRadius,
                ctx.StartAtLocation && !Entered(ctx.StartLocation), ctx.EndAtLocation && !Entered(ctx.EndLocation), rules, ctx.Tally)
            is (string refusal, string notLevel))
            return new Refusal(refusal, notLevel, path[0], path[0], path[path.Count - 1]);
        return null;
    }

    /// <summary>Why <paramref name="road"/>'s end at its location (its start where <paramref name="atStart"/>) is a duplicate of a
    /// way in there: arriving the way another way into it does (<see cref="ReEndOnAWayIn"/>), or, at a placed Location it lays no
    /// way onto, kept at its ring beside the road already serving it (<see cref="KeptAtItsRingBesideItsRoad"/>); with where that
    /// way's road is (<see cref="Refusal.ReEnd"/>). Null where neither, and at an end that is no way end (<see cref="WayEnd"/>).
    /// The one list's (<see cref="LocationEndRefusal"/>), asked early by <see cref="PlanLocationEnds"/> of an end whose way in
    /// waits on nothing the other end lays.</summary>
    private static Refusal? DuplicateEndRefusal(PlannedRoad road, bool atStart, RoadRules rules)
    {
        LocationEndContext ctx = road.Ends;
        List<Vector2> path = road.Path;
        var (centre, asked, atLocation, placedLocation) = atStart
            ? (road.StartCenter, ctx.StartRadius, ctx.StartAtLocation, ctx.StartLocation)
            : (road.EndCenter, ctx.EndRadius, ctx.EndAtLocation, ctx.EndLocation);
        if (!ctx.Any || path.Count < 2 || !atLocation || !WayEnd(centre, asked)) return null;
        Vector2 location = placedLocation?.Centre ?? centre;
        LocationWaysIn.Way? arrival = ArrivalAt(location, atStart, road.Plans, road.Entries, placedLocation);
        if (ReEndOnAWayIn(location, arrival, rules) is Vector2 onItsRoad)
            return new Refusal(BesideItsApproachRefusal, path[atStart ? 0 : path.Count - 1]) { ReEnd = (location, onItsRoad) };
        // Kept at a placed Location's ring (no way onto its landing laid), the Location reached already: that stretch is a
        // second road to the Location, a duplicate as on the same side where its road meets the road serving it straight
        // away; meeting it farther or not at all, searched again from that road all the same, keeping its own way in if refused.
        if (placedLocation != null && !road.Entries.Exists(e => e.placedLocation == placedLocation)
            && KeptAtItsRingBesideItsRoad(path, atStart, centre, asked, location, arrival, ctx.Width, rules, out bool farther) is Vector2 junction)
            return new Refusal(KeptAtItsRingRefusal, path[atStart ? 0 : path.Count - 1]) { ReEnd = (location, junction), Farther = farther };
        return null;
    }
    private static readonly object m_recordGate = new object();
    [System.ThreadStatic] private static int m_islandRoads;
    /// <summary>This island's network version: one more at every write to what a road's search, its build and the served
    /// test read (the grid's points, the staircases and their laid layouts, the viaducts laid, the locations landed on, the
    /// crossings recorded, the locations off their level, the join's hints). Each owner bumps it as it writes, on the thread
    /// that writes, which is the island's own worker: islands are disjoint, so another island's writes leave it alone.
    /// Unchanged between two calls, the network an island's roads read is the same (<see cref="GenerateRoutedRoads"/>'s
    /// join memo). Each value is taken once in the process (<see cref="s_networkVersions"/>), a thread's first read included,
    /// so it names one thread's network state only: the carry cache (<see cref="RoadStairRuns"/>' CarryKey) outlives the
    /// generation and is read on the main thread too (manual roads), where a per-thread count met a worker's. Its readers
    /// only compare it for equality.</summary>
    [System.ThreadStatic] private static int t_networkVersion;
    /// <summary>The last network version handed out in the process (<see cref="IslandNetworkVersion"/>); 0 is never one.</summary>
    private static int s_networkVersions;
    internal static int IslandNetworkVersion =>
        t_networkVersion != 0 ? t_networkVersion : t_networkVersion = System.Threading.Interlocked.Increment(ref s_networkVersions);
    /// <summary>The points of the stored network a join may aim at, by the rule generation's hints follow (GenerateRoadCore):
    /// none on a crossing and none on a staircase, since a join aimed at one built a second bridge out to a waypoint in
    /// mid-river, and there is no road on a staircase to join. Generation adds its hints as it builds, from the road's own
    /// path; a stored network has no paths, so these are its points within half a road width of a crossing's banks or a
    /// staircase's ends, bank to bank and end to end, dropped. The one owner of joining a network (docs/OWNERS.md).</summary>
    internal static List<Vector2> JoinTargets(Func<Vector2, bool> allowed)
    {
        var spans = StructureSpans();
        return RoadSpatialGrid.RoadTargets(p => allowed(p) && !OnStructureSpan(p, spans));
    }

    /// <summary>The crossings bank to bank and the staircases end to end, where no join aims (<see cref="JoinTargets"/>).</summary>
    private static List<(Vector2 a, Vector2 b)> StructureSpans()
    {
        var spans = new List<(Vector2 a, Vector2 b)>();
        foreach (RoadCrossing crossing in CrossingsSnapshot()) spans.Add((crossing.FromBank, crossing.ToBank));
        foreach (StairRun run in StairStructures.Runs) spans.Add((run.From, run.To));
        return spans;
    }

    /// <summary>Where a second road at <paramref name="location"/> sets off from the road already serving it, searched again from
    /// there (<see cref="KeptAtItsRingBesideItsRoad"/>): of the ways in there (<see cref="LocationWaysIn.There"/>, the one owner),
    /// an approach staircase's foot where its road meets it, or a point of a road's last stretch a join may aim at
    /// (<see cref="JoinTargets"/>' rule: none on a crossing or a staircase) a road <paramref name="width"/> wide may set off from, clear of every location's footprint
    /// (<see cref="RoadLocationProtection.BlocksSegment"/> at its clearance), the one nearest <paramref name="from"/>. Null where none.</summary>
    internal static Vector2? OnItsServingRoad(Vector2 location, Vector2 from, float width)
    {
        List<(Vector2 a, Vector2 b)>? spans = null;
        float clearance = RoadLocationProtection.Clearance(width);
        Vector2? best = null;
        void Take(Vector2 p)
        {
            if (best == null || (p - from).sqrMagnitude < (best.Value - from).sqrMagnitude) best = p;
        }
        foreach (LocationWaysIn.Way way in LocationWaysIn.There(location))
        {
            if (way.Approach is StairRun run) { Take(RoadStairRuns.RoadEndOf(run, location)); continue; }
            spans ??= StructureSpans();
            foreach (Vector2 p in way.Line)
                if (!RoadLocationProtection.BlocksSegment(p, p, clearance, default) && !OnStructureSpan(p, spans)) Take(p);
        }
        return best;
    }

    internal static void IslandNetworkChanged() => t_networkVersion = System.Threading.Interlocked.Increment(ref s_networkVersions);

    /// <summary>Runs <paramref name="work"/> with this thread's <see cref="IslandNetworkVersion"/> pinned to
    /// <paramref name="version"/> (for read-only pricing workers sharing their island's immutable network state).</summary>
    internal static T WithIslandNetworkVersion<T>(int version, Func<T> work)
    {
        int previous = t_networkVersion;
        t_networkVersion = version;
        try { return work(); }
        finally { t_networkVersion = previous; }
    }
    [System.ThreadStatic] internal static RoadIslandActivity.Token? IslandActivity;
    /// <summary>How many of an island's destinations the finished network
    /// reaches. Measured rather than tallied from what the planner attempted:
    /// a destination can be reached by a road built to its neighbour, and a
    /// road refused between two touching locations can leave one reached anyway
    /// because the network already runs through its footprint. Counting
    /// attempts answers neither.
    ///
    /// Islands are disjoint, so this is stable while other islands commit.</summary>
    private static void CountDestinationsReached(Island island,
        List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        bool[] served = ServedDestinations(selected, rules);
        int reached = 0; foreach (bool s in served) if (s) reached++;
        if (RoadsLog) { LogUnconnected(selected, rules); EntranceArrivals.Log(selected, rules); }
        IslandActivity?.Measured(served);
        if (Tally is IslandTally t) { System.Threading.Interlocked.Add(ref t.Selected, selected.Count); System.Threading.Interlocked.Add(ref t.Connected, reached); }
        if (!CountsShown) return;
        System.Threading.Interlocked.Add(ref m_destinationsSelected, selected.Count);
        System.Threading.Interlocked.Add(ref m_destinationsConnected, reached);
    }

    /// <summary>Marks a location done, noting whether the network serves it. Called by the island's serial planner.</summary>
    internal static void SettleDestination(List<(string name, Vector3 position, float radius)> locations, int index, RoadRules rules)
    {
        var activity=IslandActivity;
        if(activity==null || index<0 || index>=locations.Count) return;
        var d=locations[index];
        activity.Settled(index, Reached(d.position,d.radius,rules, d.name));
    }

    /// <summary>With <see cref="RoadsLog"/>: every destination the network does not reach, and how its last road attempt failed.</summary>
    private static void LogUnconnected(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        foreach (var d in selected)
        {
            if (Reached(d.position, d.radius, rules, d.name)) continue;
            var key = LocationKey(new Vector2(d.position.x, d.position.z));
            string last = UnreachedWhy(d.position);
            string stairs = m_stairsFailed.TryGetValue(key, out string? st) ? $"; stairs tried: {st}" : "; stairs not tried";
            if (PlacedLocations.TryGetReady(new Vector2(d.position.x, d.position.z), out PlacedLocation placed))
                stairs += NearestToLanding(placed);
            Log.LogDebug(FormattableString.Invariant($"  unconnected: {d.name} at ({d.position.x:F0}, {d.position.z:F0}): {last}{stairs}"));
        }
    }

    /// <summary>How the last road attempt to an unreached destination failed, as the log says it.</summary>
    internal static string UnreachedWhy(Vector3 position)
    {
        var key = LocationKey(new Vector2(position.x, position.z));
        if (PlacedLocations.NotPlacedWhy(new Vector2(position.x, position.z)) is string why) return $"given no road ({why})";
        return m_builtTo.ContainsKey(key)
            ? "a road was built to it but stops short" + (m_lastFailure.TryGetValue(key, out string? f0) ? $" (a refused attempt: {f0})" : "")
            : m_lastFailure.TryGetValue(key, out string? f) ? f : "never attempted";
    }

    private static void RefreshDestinationsReached(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        var activity=IslandActivity;
        if(activity!=null && activity.ReachSampleDue()) activity.Measured(ServedDestinations(selected, rules));
    }

    private static bool[] ServedDestinations(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        var served=new bool[selected.Count];
        for(int i=0;i<selected.Count;i++) served[i]=Reached(selected[i].position,selected[i].radius,rules, selected[i].name);
        return served;
    }

    /// <summary><see cref="Reached(Vector2, float, string?)"/> for a location's world position. The one owner of what counts as reached (docs/OWNERS.md).</summary>
    internal static bool Reached(Vector3 centre, float radius, RoadRules rules, string? name = null) => Reached(new Vector2(centre.x, centre.z), radius, rules, name);

    /// <summary>Whether the network already serves a plain point, a location of none (road_connect's mark), with a connection a
    /// player uses as it stands: network <paramref name="allowed"/> admits (the point's island) on the road there or within one
    /// path cell past its edge (<see cref="ReachPastEdge"/>, as a location is reached past its keep-out edge: no road shorter than
    /// the search's resolution can be built to it), road or a staircase's walked piece, whose surface is a step
    /// (<see cref="StairLayout.Walkable"/>) from the point's finished ground (<see cref="StructureGround.At"/>). Nearness alone is not: a road raised or cut beside the
    /// point is no way onto it. Nor is the search's junction at grade (<see cref="RoadSpatialGrid.TryGetRoadAtGradeWithin"/>,
    /// <see cref="RoadPathfinder.JunctionStep"/>): that is where a road may be built to the network, not a way already walked.
    /// <see cref="JoinTo"/>'s served test for a point.</summary>
    internal static bool Reached(Vector2 point, Func<Vector2, bool>? allowed, RoadRules rules)
    {
        float ground = StructureGround.At(GenerationWorld, rules)(point);
        return NetworkNear(point, RoadConstants.RoadWidth * 0.5f + ReachPastEdge, (q, h) => (allowed == null || allowed(q)) && StairLayout.Walkable(ground, h), true);
    }

    /// <summary>How far past a location's keep-out edge (<see cref="KeepOutEdge"/>) the network may run and still reach
    /// it: one path cell, the search's own resolution.</summary>
    internal const float ReachPastEdge = RoadPathfinder.CellSize;

    /// <summary>
    /// How far from a location's centre the network may stand and still reach it at its ring, as <see cref="Reached"/> measures
    /// it: its keep-out edge (<see cref="KeepOutEdge(Vector2, float, float, bool)"/>, by the same branches) and
    /// <see cref="ReachPastEdge"/> past it, read without the footprint index (RoadLocationProtection), whose build reads every
    /// location's prefab. A location placed before its roads is read from its saved record (<see cref="PlacedLocations.TryGet"/>):
    /// its levelling, and the ground that levelling shapes (<see cref="LocationLevelling.GroundReach"/>) in place of its whole
    /// footprint, whose paint only the prefab gives; any other from its exterior radius <paramref name="radius"/>, the index's
    /// own answer before it is built. Ready on its landing, or not on the preload list, it keeps its whole footprint; else the
    /// ground it shapes (<see cref="LocationLevelling.ArrivalReach"/>). A distance only: whether the network there reaches the
    /// location (its height, its landing, its side) is <see cref="Reached"/>'s.
    /// </summary>
    internal static float ArrivalReach(Vector2 centre, float radius)
    {
        IReadOnlyList<LevelOp>? ops = PlacedLocations.TryGet(centre, out PlacedLocationRecord record) ? record.Ops : null;
        float whole = ops != null ? Mathf.Max(radius, LocationLevelling.GroundReach(ops)) : radius;
        bool keepsWhole = PlacedLocations.TryGetReady(centre, out _) || !PlacedLocations.Preloaded(centre);
        float edge = keepsWhole ? whole : Mathf.Max(radius, LocationLevelling.ArrivalReach(ops, radius, whole));
        return edge + RoadLocationProtection.Clearance(RoadConstants.RoadWidth) + ReachPastEdge;
    }

    /// <summary>
    /// How far over or under the location's own level (<see cref="ArrivalHeight"/>) the network may end and still reach it: the one
    /// height for "reached" (<see cref="Reached"/>, <see cref="LandingReached"/>) and for refusing a road whose end does not
    /// (<see cref="EndNotLevel"/>). About a step (a road ending more than about a step under or over the location's
    /// ground is not reached; it gets an approach or the location goes unserved). 1.5 m: a stair and a half
    /// (<see cref="StairLayout.PieceRise"/>), which the player walks up over the ground between a road's end and the location's
    /// edge (at least half a road's width, its blend and a path cell, 4 m or more: under 21 degrees). More is a climb: a
    /// staircase is laid onto it where one can be (from <see cref="StairLayout.StairFitsFrom"/> off, where a stair fits), and without one
    /// the end does not reach it.
    /// </summary>
    public const float ReachRise = 1.5f;

    /// <summary>
    /// Whether an approach staircase is laid onto the location at <paramref name="centre"/> (its prefab <paramref name="prefab"/>,
    /// null where not known) where a road's end does not come level with it (onto a placed
    /// location's landing, <see cref="PlanEntryFrom"/>): at a boss's entrance anywhere (<see cref="OwnLandingOnly"/>), and at
    /// every other location only in the Mountains, by the biome at its centre. Everywhere the network must first end level with
    /// the location to reach it (<see cref="ReachRise"/>, <see cref="Reached"/>): elsewhere an end not level and with no road onto
    /// its landing is refused (<see cref="EndNotLevel"/>); a location outside the Mountains left unserved that way then falls back
    /// to a road ending off its level (<see cref="ReachOffLevel"/>). The one owner of that choice. From a road's end at
    /// <paramref name="fromHeight"/> (null where not known), none down to a custom location standing below it (its own level,
    /// <see cref="CustomLevel"/>, more than <see cref="StairLayout.StairFitsFrom"/> under the end, where a stair would fit): its first
    /// attempt leaves it unserved, and its fallback ends the road at its ring off its level, with no stand-off
    /// (<see cref="StandOffLevel"/> stands an end off only below the location). A staircase down onto such a location's flat ended
    /// in the rocks the location keeps round it. Onto any of a placed location's arrival targets (<paramref name="onto"/>: one of its
    /// <see cref="PlacedLocationShape.DoorLandings"/> entrances, its levelled ground as a whole, its own landing) in every biome, as in
    /// the Mountains: where the way on from the road's end to the target is refused for a road, a staircase is tried, laid and judged
    /// as every approach staircase is (<see cref="PlanEntryFrom"/>), its top held to the same lip a road's end is
    /// (PlacedLocationShape.Ends, PlacedLocationShape.OnItsLip). Never at a Location whose rule says no staircase serves it
    /// (<see cref="LocationRules.Staircase"/>, read through <see cref="LocationRules.For"/>): its roads end on its landing or at
    /// its ring as anywhere else, and the refusal names the rule (<see cref="LocationRules.NoStaircase"/>).
    /// </summary>
    internal static bool ApproachStairsAt(Vector2 centre, string? prefab, RoadRules rules, float? fromHeight = null, PlacedLocationShape? onto = null) =>
        ApproachStairsRefusal(centre, prefab, rules, fromHeight, onto) == null;

    internal const string OutsideTheMountains = "outside the mountains";
    internal const string DownOntoCustomLocation = "down onto a custom location below the road's end";

    /// <summary>Why <see cref="ApproachStairsAt"/> says no, one text per reason (the rule's own, or outside the mountains, or down onto
    /// a custom location), or null when a staircase may serve the approach.</summary>
    internal static string? ApproachStairsRefusal(Vector2 centre, string? prefab, RoadRules rules, float? fromHeight = null, PlacedLocationShape? onto = null)
    {
        // A Location whose rule says no staircase serves it: none, onto any target, in any biome, from any height.
        if (LocationRules.NoStaircase(prefab) is string noStaircase) return noStaircase;
        if (prefab != null && OwnLandingOnly(prefab)) return null;
        // Every location on the fallback (HeightNeeded false, OffLevelAllowed): the road ends at its ring, no staircase.
        if (!HeightNeeded(centre)) return OutsideTheMountains;
        if (fromHeight is float from && CustomLevel(centre, prefab, out _, rules) is float own && from - own > StairLayout.StairFitsFrom) return DownOntoCustomLocation;
        // Onto a placed Location's arrival target (an entrance, its levelled ground, its landing) in every biome: a road onto it that
        // fails gives way to a staircase on every rung of the arrival ladder (PlanArrival), held to the same lip (PlacedLocationShape.Ends).
        if (onto != null) return null;
        var world = GenerationWorld;
        return world == null || RoadRules.For(RoadBiome.OfLocation(world, centre)).ApproachStairs ? null : OutsideTheMountains;
    }

    /// <summary>Whether a road may reach a placed location at its ring: not where it takes a staircase (<see cref="ApproachStairsAt"/>),
    /// nor a location with a door (<see cref="PlacedLocationShape.HasDoor"/>: only a road to its door reaches it). The reached test
    /// (<see cref="Reached"/>) and the refusal of a road kept at a ring both read it.</summary>
    private static bool RingEnterable(PlacedLocation placedLocation, RoadRules rules) =>
        !ApproachStairsAt(placedLocation.Centre, placedLocation.Record.Prefab, rules) && !PlacedLocationShape.ReachedOnlyAtADoor(placedLocation.Record.Prefab);

    /// <summary>How many of the search's junction steps (RoadRules.JunctionStep) an end kept at a ring may stand off
    /// its landing and still reach it (<see cref="RingLevel"/>).</summary>
    private const float RingLevelSteps = 2f;

    /// <summary>Whether an end kept at a location's ring reaches its arrival level: within the search's existing two junction
    /// steps of its landing (ArrivalHeight), even on the fallback. Mistlands locations retain arrivals at any height.
    /// A custom location standing above its end still uses its
    /// separate stand-off (OffLevelAt); it is not an arrival kept at the ring. Without a preload, ArrivalHeight supplies
    /// the expected flat or the ground at the footprint's edge on this bearing, as for every other arrival.</summary>
    private static bool RingLevel(Vector2 centre, float radius, Vector2 from, float height, RoadRules rules) =>
        GenerationWorld is { } world && RoadRules.For(RoadBiome.OfLocation(world, centre)).RingAnyHeight
        || StandOffLevel(centre, radius, rules) is float own && height < own
        || ArrivalHeight(centre, radius, from) is not float landing || FloatBits.Abs(height - landing) <= RingLevelSteps * rules.JunctionStep;

    /// <summary>The rung a road's end kept at a Location's ring is named when it is more than <see cref="ReachRise"/> off its arrival
    /// height (<see cref="KeptAtTheRing"/>'s off): the Mistlands' any-height ring.</summary>
    internal const string OffLevelRing = "ring-offlevel";

    /// <summary>For the [WAYIN] line: how far a "ring-offlevel" end is off its arrival height, " (+12.7 m)", else nothing.</summary>
    private static string RingOffText(PlannedRoad road, PlacedLocation placedLocation, bool atStart, string rung, RoadRules rules) =>
        rung == OffLevelRing && KeptAtTheRing(road, placedLocation, atStart, out float off, rules) && !float.IsNaN(off)
            ? FormattableString.Invariant($" ({off:+0.0;-0.0} m)") : "";

    /// <summary>The rungs of the arrival ladder at a placed Location with an entrance that may also be reached at its ring
    /// (<see cref="PlanArrival"/>): a road onto an entrance's landing, a staircase onto an entrance's landing, the fallback
    /// landing (a road, then a staircase), and the road's end kept at the ring as far off as <see cref="RingLevel"/> allows.</summary>
    internal enum ArrivalRung { WayInRoad, WayInStairs, Fallback, RingNearby }

    /// <summary>The order the arrival ladder tries its rungs in (<see cref="PlanArrival"/>): as the ways were tried before the
    /// ladder (every way onto the entrance and the fallback, then the ring). As set (RoadRules, the config's; tests vary it).</summary>
    internal static ArrivalRung[] ArrivalOrder => RoadRules.Ambient.ArrivalOrder;

    /// <summary>
    /// Whether the road's end at <paramref name="placedLocation"/> may be kept at its ring: a Location reached at its ring from the
    /// side it is entered from (<see cref="RingEnterable"/>, PlacedLocation.OnEntranceSide), by <see cref="RingLevel"/>'s own verdict
    /// (its exemptions: the Mistlands at any height, a custom Location's stand-off). <paramref name="off"/>: the end's height over
    /// its arrival height (<see cref="ArrivalHeight"/>), NaN where not known.
    /// </summary>
    private static bool KeptAtTheRing(PlannedRoad road, PlacedLocation placedLocation, bool atStart, out float off, RoadRules rules)
    {
        off = float.NaN;
        Vector2 end = road.Path[atStart ? 0 : road.Path.Count - 1];
        if (!RingEnterable(placedLocation, rules) || !placedLocation.OnEntranceSide(end)) return false;
        if (RoadEnd(atStart, road.Path, road.Plans, road.Stairs, road.Crossings) is not { } arrival) return false;
        float radius = atStart ? road.Ends.StartRadius : road.Ends.EndRadius;
        if (ArrivalHeight(placedLocation.Centre, radius, arrival.end) is float landing) off = arrival.height - landing;
        return RingLevel(placedLocation.Centre, radius, arrival.end, arrival.height, rules);
    }

    /// <summary>
    /// The way a road arrives at a placed Location, rung by rung in <see cref="ArrivalOrder"/>, at a Location with an entrance that
    /// may also be reached at its ring (<see cref="KeptAtTheRing"/>); at any other, every way onto its landings as before
    /// (<see cref="PlanEntry"/>). True with the way onto a landing planned; false where none was, <paramref name="rung"/> saying
    /// whether the end is kept at its ring on a rung (the ring's own refusal, <see cref="NoWayOntoTheLanding"/>, still judges it) or
    /// not ("unreached"). Every way is judged by its own owners (<see cref="PlanEntry"/>); only the order is the ladder's.
    /// </summary>
    /// <param name="refusedBefore">For the log (EntranceArrivals.Laid, Ring, the [WAYIN] line): every refusal met before the way taken,
    /// each rung's, target's and start's (<see cref="PlanEntry"/>'s own record), or every refusal where none was taken. Log only:
    /// the verdicts read <paramref name="noEntry"/>.</param>
    private static bool PlanArrival(PlannedRoad road, PlacedLocation placedLocation, bool atStart, float? farGround,
        out RoadSpatialGrid.PlannedPath? entryRoad, out RoadStairSpan? entryStairs, out string noEntry, out EntranceArrivals.Arrival? arrival, out string rung,
        out string refusedBefore, RoadRules rules)
    {
        // Every rung, target and start of this arrival shares one set of support answers for its approaches (StretchAnswers.ForAnArrival).
        using RoadStairRuns.StretchAnswers.ArrivalScope sharedAnswers = RoadStairRuns.StretchAnswers.ForAnArrival();
        List<Vector2> path = road.Path;
        Vector2 end = path[atStart ? 0 : path.Count - 1];
        float width = road.Ends.Width;
        // Neither a road nor a staircase onto the landing: the road ends where a staircase climbing less than a player's height
        // would have met it (PlanEntryFrom), the Location reached nearby.
        string Way(EntranceArrivals.Arrival? a, RoadSpatialGrid.PlannedPath? r, RoadStairSpan? s) =>
            r == null && s == null ? "nearby" : a != null && a.Target.Entrance < 0 ? "fallback" : r != null ? "level" : "stairs";
        // A ring end more than ReachRise off its arrival height (or of unknown height) is "ring-offlevel": the Mistlands' any-height ring, kept as
        // the last backup. "nearby" is Way()'s alone: the ladder's last resort.
        string Ring(float off) => float.IsNaN(off) ? OffLevelRing : StairLayout.Walkable(off, 0f) ? "level-ring" : FloatBits.Abs(off) <= ReachRise ? "within1.5" : OffLevelRing;
        // The last resort, once every way that arrives level was refused (every target, start and rung): the road ends where its
        // staircase onto the landing would climb less than a player's height, up to a player's height off the landing
        // (PlanEntryFrom's lastResort, PlacedLocationShape.ArrivesNearby). Never before: a road brought level comes first.
        bool LastResort(out RoadSpatialGrid.PlannedPath? r, out RoadStairSpan? s, out EntranceArrivals.Arrival? a, out string saidHere) =>
            PlanEntry(placedLocation, atStart, path, road.Plans, road.Stairs, road.Crossings, width, out r, out s, out _, out a, out saidHere, farGround,
                EntryWays.Stairs, true, true, rules, lastResort: true);
        // A join's first pass (JoinTo, RoadOntoAnEntranceOnly): a road onto an entrance (the ladder's first rung, ArrivalOrder),
        // never onto the fallback landing, or no arrival at all.
        if (RoadOntoAnEntranceOnly(placedLocation))
        {
            bool onlyRoad = PlanEntry(placedLocation, atStart, path, road.Plans, road.Stairs, road.Crossings, width, out entryRoad, out entryStairs, out noEntry,
                out arrival, out refusedBefore, farGround, EntryWays.Road, true, false, rules);
            rung = onlyRoad ? Way(arrival, entryRoad, entryStairs) : "unreached";
            return onlyRoad;
        }
        if (placedLocation.Entrances.Count == 0 || !RingEnterable(placedLocation, rules) || RingRequiresLandingFor(placedLocation) || !placedLocation.OnEntranceSide(end))
        {
            bool entered = PlanEntry(placedLocation, atStart, path, road.Plans, road.Stairs, road.Crossings, width, out entryRoad, out entryStairs, out noEntry,
                out arrival, out refusedBefore, farGround, EntryWays.Both, true, true, rules);
            if (!entered && LastResort(out entryRoad, out entryStairs, out arrival, out _))
            {
                if (arrival != null) arrival = new EntranceArrivals.Arrival(arrival.Target, refusedBefore);
                noEntry = "";
                entered = true;
            }
            else if (!entered) EntranceArrivals.Failed(placedLocation, refusedBefore);
            rung = entered ? Way(arrival, entryRoad, entryStairs) : "unreached";
            return entered;
        }
        var tried = new List<string>();
        // For the log: each rung's every refusal (PlanEntry's tried), named by its rung.
        var said = new List<string>();
        entryRoad = null;
        entryStairs = null;
        arrival = null;
        foreach (ArrivalRung step in rules.ArrivalOrder)
        {
            if (step is ArrivalRung.WayInRoad or ArrivalRung.WayInStairs or ArrivalRung.Fallback)
            {
                if (step == ArrivalRung.Fallback && placedLocation.Fallback == null) continue;
                EntryWays only = step == ArrivalRung.WayInRoad ? EntryWays.Road : step == ArrivalRung.WayInStairs ? EntryWays.Stairs : EntryWays.Both;
                if (PlanEntry(placedLocation, atStart, path, road.Plans, road.Stairs, road.Crossings, width, out entryRoad, out entryStairs, out string why,
                        out arrival, out string rungSaid, farGround, only, step != ArrivalRung.Fallback, step == ArrivalRung.Fallback, rules))
                {
                    if (rungSaid != "") said.Add(step + ": " + rungSaid);
                    refusedBefore = string.Join(" || ", said);
                    // The ways the earlier rungs refused carried on the way taken (EntranceArrivals.Laid prints them).
                    if (arrival != null) arrival = new EntranceArrivals.Arrival(arrival.Target, refusedBefore);
                    noEntry = "";
                    rung = Way(arrival, entryRoad, entryStairs);
                    return true;
                }
                if (why != "") tried.Add(why);
                if (rungSaid != "") said.Add(step + ": " + rungSaid);
                continue;
            }
            if (KeptAtTheRing(road, placedLocation, atStart, out float off, rules))
            {
                noEntry = string.Join(" | ", tried);
                refusedBefore = string.Join(" || ", said);
                // Every rung's refusal on the one log line (EntranceArrivals), not only the last rung's.
                if (refusedBefore != "") EntranceArrivals.Failed(placedLocation, refusedBefore);
                rung = Ring(off);
                return false;
            }
        }
        refusedBefore = string.Join(" || ", said);
        if (LastResort(out entryRoad, out entryStairs, out arrival, out _))
        {
            if (arrival != null) arrival = new EntranceArrivals.Arrival(arrival.Target, refusedBefore);
            noEntry = "";
            rung = Way(arrival, entryRoad, entryStairs);
            return true;
        }
        noEntry = string.Join(" | ", tried);
        if (refusedBefore != "") EntranceArrivals.Failed(placedLocation, refusedBefore);
        rung = "unreached";
        return false;
    }

    /// <summary>The one test of whether the network reaches the location at <paramref name="flat"/> (exterior
    /// <paramref name="radius"/>, as asked, not trimmed), measured at the trim's keep-out edge (<see cref="KeepOutEdge"/>):
    /// for the count, the planner's join (<see cref="JoinLocation"/>) and whether a road's own stub to the location is dropped
    /// where it merges (<see cref="EndReached"/>).
    ///
    /// Reached only where the network ends level with the location (<see cref="ReachRise"/> of <see cref="ArrivalHeight"/>, the
    /// location's own level, or its ground at its edge on the network's side), by road or by a staircase's walked piece, its top or foot, in every biome. A placed location is reached
    /// on its landing (<see cref="LandingReached"/>), and outside the Mountains (<see cref="ApproachStairsAt"/>) at its ring as
    /// well, within two junction steps of its landing (Mistlands exempt, <see cref="RingLevel"/>), but for a location with a door (a crypt, <see cref="PlacedLocationShape.DoorLandings"/>): only
    /// a road that reaches its door reaches it. A location that waits for its placing and was not placed before its roads is never reached
    /// (<see cref="PlacedLocations.NotPlaced"/>). A point with no radius (a junction) is reached at any height, and so is a
    /// location on the fallback on its landing; at its ring it still asks RingLevel (<see cref="HeightNeeded"/>, <see cref="ReachOffLevel"/>), and is not reached by
    /// network a ridge stands between it and the location (<see cref="BehindRidge"/>).</summary>
    internal static bool Reached(Vector2 flat, float radius, RoadRules rules, string? name = null)
    {
        // A location placed before its roads is reached on its landing, not at its ring.
        // A boss's entrance only by a road onto its own landing (OwnLandingOnly): placed, once one was carried onto it;
        // not placed, never by a road passing within reach (the count and the planner's join alike).
        // A location with a door only on its door landing (PlacedLocationShape.DoorLandings: a crypt's road reaches its door).
        // At any height only on the fallback, its first attempt at height having left it unserved (HeightNeeded).
        bool height = HeightNeeded(flat);
        // A custom location reached without its own height stands its road's end off (StandOffLevel): on the fallback, or
        // with no flat nor landing.
        float? standOff = radius > 0f ? StandOffLevel(flat, radius, rules, name) : null;
        // The fallback keeps its ring height guard (RingLevel), and never reaches from behind a ridge (BehindRidge).
        // At its ring, and only there (not on its landing), a custom location standing its end off is reached at its stand-off
        // (AtStandOff, the cheap test first).
        Func<Vector2, float, bool>? atRing = radius > 0f && !height ? (q, h) => OffLevelAt(flat, radius, standOff, q, h, rules) : null;
        float fallbackReach = radius > 0f ? FallbackReach(flat, radius, standOff) : 0f;
        if (radius > 0f && PlacedLocations.TryGetReady(flat, out PlacedLocation placed))
        {
            if (OwnLandingOnly(placed.Record.Prefab)) return PlacedLocations.Landed(placed.Centre);
            if (height ? LandingReached(placed) : PlacedLocations.Landed(placed.Centre))
                return true;
            if (!RingEnterable(placed, rules)) return false;
            // At its ring only on the side it is entered from (PlacedLocation.OnEntranceSide): behind a crypt stands its back wall,
            // behind a Dvergr town entrance blocked rock.
            Func<Vector2, float, bool> ring = (q, h) => placed.OnEntranceSide(q) && OffLevelAt(flat, radius, standOff, q, h, rules);
            return NetworkNear(flat, height ? KeepOutEdge(flat, radius, RoadConstants.RoadWidth) + ReachPastEdge : fallbackReach, ring, !height);
        }
        // One that waits for its placing and was not placed before its roads gets no road
        // (PlacedLocations.NotPlaced), nor is it reached by one passing within reach of its ring.
        if (radius > 0f && PlacedLocations.NotPlaced(flat)) return false;
        if (name != null && OwnLandingOnly(name)) return false;
        float reach = radius > 0f
            ? KeepOutEdge(flat, radius, RoadConstants.RoadWidth)
            : radius;
        // A staircase is the network too: a road that reaches a location by one ends on its top or foot,
        // with no road there (MountainCave02 -2560,1536: its staircase's top 38.8 m out, the
        // nearest road 52 m, counted unreached).
        if (atRing != null) return NetworkNear(flat, fallbackReach, atRing, true);
        // With no flat nor landing, at height a custom location stands its road's end off where it stands above it; one
        // under the network is reached level with its edge, as every other location.
        if (standOff is float own && ArrivalLevelFrom(flat, radius) is Func<Vector2, float> edge)
            return NetworkNear(flat, fallbackReach, (q, h) => h >= own
                ? (q - flat).sqrMagnitude <= (reach + ReachPastEdge) * (reach + ReachPastEdge) && FloatBits.Abs(h - edge(q)) <= ReachRise
                : OffLevelAt(flat, radius, standOff, q, h, rules), false);
        return NetworkNear(flat, reach + ReachPastEdge, radius > 0f ? ArrivalLevelFrom(flat, radius) : null);
    }

    /// <summary>Whether a road must end level with the location at <paramref name="centre"/> to reach it (<see cref="ReachRise"/>,
    /// <see cref="Reached"/>), the one owner behind the reached test, the refusal of a road whose end is not
    /// (<see cref="EndNotLevel"/>) and the search to level doors only (<see cref="OnlyLevelDoors"/>): everywhere, but at a
    /// location whose first attempt, at height, left it unserved and which is tried again without it
    /// (<see cref="ReachOffLevel"/>, in the Mountains only a custom location). Mountains strict; everywhere else first arrive at
    /// height, and only where no road can, fall back to the road ending at the location's ring off its level, the location reached.</summary>
    internal static bool HeightNeeded(Vector2 centre) => !m_offLevel.ContainsKey(LocationKey(centre));

    /// <summary>The locations reached without height (<see cref="ReachOffLevel"/>), by identity (<see cref="LocationKey"/>):
    /// while a location's second attempt runs, and after it for good where it reached the location.</summary>
    private static readonly StagedMap<(float, float), bool> m_offLevel = new();
    /// <summary>The custom locations among the destinations (<see cref="IsModLocation"/>), by identity (<see cref="LocationKey"/>), for the
    /// tests that know a location by its centre only (a road's trim, <see cref="OffLevelStandOff"/>): noted as an island's
    /// destinations are planned (<see cref="GenerateRoutedRoads"/>) and as a location falls back (<see cref="ReachOffLevel"/>).</summary>
    private static readonly StagedMap<(float, float), bool> m_customLocations = new();

    /// <summary>Changes to the arrival state since it was read: lets the saved-record owner retain an unread record
    /// until this version rewrites that state. Not saved and not part of the network's identity.</summary>
    internal static long ReachedLocationsRevision => System.Threading.Interlocked.Read(ref s_reachedLocationsRevision);
    private static long s_reachedLocationsRevision;

    /// <summary>The arrival state changed on this thread: a new revision, but for a write an island hidden while it builds keeps
    /// to itself (StagedMap), whose revision comes at its show (<see cref="FoldStagedReached"/>).</summary>
    private static void ReachedChanged()
    {
        if (!CrossIslandReads.IsHidden(CrossIslandReads.Tag)) System.Threading.Interlocked.Increment(ref s_reachedLocationsRevision);
    }

    /// <summary>A hidden island's arrival identities and stand-offs (off level, custom, kept stand-off, and their removals) join the
    /// published ones: at its show, on the main thread, one revision when a saved arrival (off level or custom,
    /// <see cref="ReachedLocations"/>) changed; the stand-offs are not saved.</summary>
    internal static void FoldStagedReached(int tag)
    {
        bool saved = m_offLevel.Fold(tag);
        saved |= m_customLocations.Fold(tag);
        bool changed = m_standOffRadius.Fold(tag) | saved;
        if (!changed) return;
        if (saved) System.Threading.Interlocked.Increment(ref s_reachedLocationsRevision);
        IslandNetworkChanged();
    }

    /// <summary>The network's arrival identities, in stable order for its saved metadata.</summary>
    internal static (Vector2 centre, bool offLevel, bool custom)[] ReachedLocations() =>
        m_offLevel.Published.Keys.Union(m_customLocations.Published.Keys).OrderBy(k => k.Item1).ThenBy(k => k.Item2)
            .Select(k => (new Vector2(k.Item1, k.Item2), m_offLevel.Published.ContainsKey(k), m_customLocations.Published.ContainsKey(k))).ToArray();

    /// <summary>The arrival identities of the locations on <paramref name="on"/> are gone (<see cref="ForgetNetworkOn"/>); the
    /// rest are kept as they are. The stand-offs measured are gone there too, or everywhere with <paramref name="everyStandOff"/>
    /// (a kept network read back: measured again as roads arrive, as a loaded network's are). A new revision only when a saved
    /// arrival (off level or custom, <see cref="ReachedLocations"/>) went: a forgetting that took none, or only stand-offs
    /// (never saved), leaves a kept arrivals record as it was read.</summary>
    private static void ForgetReachedOn(Func<Vector2, bool> on, bool everyStandOff)
    {
        bool removed = false;
        foreach (var store in new[] { m_offLevel.Published, m_customLocations.Published })
            foreach (var key in store.Keys) if (on(new Vector2(key.Item1, key.Item2)) && store.TryRemove(key, out _)) removed = true;
        foreach (var key in m_standOffRadius.Published.Keys)
            if (everyStandOff || on(new Vector2(key.Item1, key.Item2))) m_standOffRadius.Published.TryRemove(key, out _);
        if (removed) System.Threading.Interlocked.Increment(ref s_reachedLocationsRevision);
        IslandNetworkChanged();
    }

    /// <summary>Replace the arrival identities when the network is loaded or reset; no locations means none are known.</summary>
    internal static void RestoreReachedLocations(IEnumerable<(Vector2 centre, bool offLevel, bool custom)>? locations = null)
    {
        m_offLevel.Clear();
        m_customLocations.Clear();
        m_standOffRadius.Clear();
        System.Threading.Interlocked.Increment(ref s_reachedLocationsRevision);
        if (locations != null)
            foreach (var location in locations)
            {
                var key = LocationKey(location.centre);
                if (location.offLevel) m_offLevel.Published[key] = true;
                if (location.custom) m_customLocations.Published[key] = true;
            }
        IslandNetworkChanged();
    }

    /// <summary>Notes the location <paramref name="name"/> at <paramref name="position"/> among <see cref="m_customLocations"/> where it is a custom location.</summary>
    internal static void NoteCustomLocation(string name, Vector3 position, RoadRules rules)
    {
        if (IsModLocation(name, rules) && m_customLocations.TryAdd(LocationKey(new Vector2(position.x, position.z)), true))
            ReachedChanged();
    }

    /// <summary>
    /// The level a road's end at the location at <paramref name="centre"/> (<paramref name="name"/>, null where only its centre
    /// is known) stands off from, or null where it does not: a custom location's in any biome (<see cref="IsModLocation"/>) reached
    /// or ended at without its own height, on the fallback (<see cref="HeightNeeded"/>) or with no flat nor landing (not placed
    /// first, no single levelled platform, <see cref="LocationLevelling.ApproachHeight"/>: its ground at its edge is all the
    /// reached test reads, the foot of the rock a fort stands on). Its own level: its landing's ground placed first, its flat,
    /// else its root (<see cref="LocationLevelling.CentreHeight"/>). Null for every vanilla location.
    /// </summary>
    private static float? StandOffLevel(Vector2 centre, float radius, RoadRules rules, string? name = null)
    {
        if (radius <= 0f || CustomLevel(centre, name, out bool levelled, rules) is not float own) return null;
        return levelled && HeightNeeded(centre) ? null : own;
    }

    /// <summary>A custom location's own level (<see cref="IsModLocation"/>, by <paramref name="name"/>, else by its
    /// centre among <see cref="m_customLocations"/>): its landing's ground placed first, its flat, else its root
    /// (<see cref="LocationLevelling.CentreHeight"/>), <paramref name="levelled"/> false for the root. Null for every vanilla
    /// location. The level <see cref="StandOffLevel"/> and <see cref="ApproachStairsAt"/> read.</summary>
    private static float? CustomLevel(Vector2 centre, string? name, out bool levelled, RoadRules rules)
    {
        levelled = false;
        var world = GenerationWorld;
        if (world == null) return null;
        if (!(name != null ? IsModLocation(name, rules) : m_customLocations.ContainsKey(LocationKey(centre)))) return null;
        levelled = true;
        if (PlacedLocations.TryGetReady(centre, out PlacedLocation placedLocation)) return placedLocation.LandingHeight;
        float root = LocationLevelling.CentreHeight(centre, world);
        float? flat = LocationLevelling.ApproachHeight(root, LocationLevelling.OpsAt(centre));
        levelled = flat.HasValue;
        return flat ?? root;
    }

    /// <summary>The one stand-off rule: how far from its centre a road's end at height <paramref name="h"/> stands at a custom
    /// location of level <paramref name="location"/> standing its end off (<see cref="StandOffLevel"/>), its ring
    /// <paramref name="ring"/> (<see cref="KeepOutEdge"/>) and past it the height the location stands over the end, over the road's
    /// grade cap (<see cref="RoadGrade.Configured"/>): a location standing above the road's end (never one below it) gets a road
    /// ending out in the open, the last climb the player's, not an end under a cliff.</summary>
    private static float StandOffRadius(float ring, float locationLevel, float h) =>
        ring + Mathf.Max(0f, locationLevel - h) / RoadGrade.Floored; // inline, not EaseLength: one rounding, as on the game's Mono

    /// <summary>MWL stand-off, 30 m past the ring: a road's end at a custom location standing above it is
    /// first tried this far past its ring (<see cref="StandOffInBand"/>); only where no end there works does it stand off at the
    /// grade (<see cref="StandOffRadius"/>). Where the grade's stand-off is nearer (a small rise), the grade's is kept.</summary>
    internal const float StandOffPastRing = 30f;

    /// <summary>Whether the grade's stand-off <paramref name="graded"/> (<see cref="StandOffRadius"/>) past the ring
    /// <paramref name="ring"/> lies beyond <see cref="StandOffPastRing"/>, so that is tried first.</summary>
    private static bool BandBefore(float ring, float graded) => graded - ring > StandOffPastRing;

    /// <summary>The end along <paramref name="dir"/> at <see cref="StandOffPastRing"/> past the ring <paramref name="ring"/>, or the
    /// nearest acceptable cell short of it within one march step (<see cref="ReachPastEdge"/>), that the owners an end is judged by
    /// accept, on the ground: dry (<see cref="RoadWater.BuiltDry(WorldGenerator, Vector2)"/>), the ground along the bearing within
    /// the grade cap (<see cref="RoadGrade.Configured"/>), not behind a ridge from the location (<see cref="BehindRidge"/>). Null where
    /// none does. The earthwork cap is the planner's: a road ending there that it refuses is searched again at the grade's
    /// stand-off (<see cref="GenerateRoad"/>). The one owner of the MWL stand-off's ends: the trim asks it
    /// (<see cref="OffLevelStandOff"/>) and so does the reached test (<see cref="AtBandEnd"/>).</summary>
    private static float? StandOffInBand(Vector2 centre, float radius, float ring, Vector2 dir, WorldGenerator world, RoadRules rules)
    {
        float H(float r) { Vector2 q = centre + dir * r; return GroundBeforeRoads(q.x, q.y, world); }
        for (float r = BandOuter(ring); r >= BandInner(ring) - 0.01f; r -= ReachPastEdge)
        {
            Vector2 at = centre + dir * r;
            if (!RoadWater.BuiltDry(world, at)) continue;
            if (FloatBits.Abs(H(r + ReachPastEdge) - H(r - ReachPastEdge)) > 2f * ReachPastEdge * RoadGrade.Configured) continue;
            if (BehindRidge(centre, radius, at, H(r), rules)) continue;
            return r;
        }
        return null;
    }

    /// <summary>The MWL stand-off's outermost end past the ring <paramref name="ring"/> (<see cref="StandOffPastRing"/>).</summary>
    private static float BandOuter(float ring) => ring + StandOffPastRing;
    /// <summary>The MWL stand-off's innermost end: one march step (<see cref="ReachPastEdge"/>) short of <see cref="BandOuter"/>.</summary>
    private static float BandInner(float ring) => BandOuter(ring) - ReachPastEdge;

    /// <summary>Whether network <paramref name="d"/> out from the location at <paramref name="centre"/> (at <paramref name="q"/>)
    /// stands at the MWL stand-off's end on its own bearing, within a path cell of it: the end the trim would choose there
    /// (<see cref="StandOffInBand"/>), so a bearing whose band end is wet, too steep or behind a ridge has none. The band's
    /// span first, the cheap test.</summary>
    private static bool AtBandEnd(Vector2 centre, float radius, float ring, Vector2 q, float d, RoadRules rules)
    {
        if (d < BandInner(ring) - ReachPastEdge - 0.01f || d > BandOuter(ring) + ReachPastEdge + 0.01f) return false;
        var world = GenerationWorld;
        if (world == null || d < 1e-3f) return false;
        return StandOffInBand(centre, radius, ring, (q - centre) * (1f / d), world, rules) is float end && FloatBits.Abs(d - end) <= ReachPastEdge;
    }

    /// <summary>Set on the road's thread while it is searched again with no MWL stand-off (<see cref="GenerateRoad"/>).</summary>
    [System.ThreadStatic] private static bool t_noStandOffBand;
    /// <summary>The road's ends on this thread stood off at the MWL stand-off (<see cref="OffLevelStandOff"/>), nearer than the
    /// grade's: each location's centre and the grade's stand-off there, the farthest the road searched again would end.</summary>
    [System.ThreadStatic] private static List<(Vector2 centre, float graded)>? t_bandedEnds;
    /// <summary>Where the road last refused on this thread was refused (<see cref="GenerateRoadCore"/>), where it says: null
    /// where it does not.</summary>
    [System.ThreadStatic] private static List<Vector2>? t_refusedAt;
    /// <summary>A road on this thread whose way onto a placed location ran beside the approach another road laid there
    /// (<see cref="ReEndOnAWayIn"/>, <see cref="DuplicateKind.SameSide"/>), whose end there is kept at its ring and meets the road
    /// already serving it within its stub's reach (<see cref="KeptAtItsRingBesideItsRoad"/>, <see cref="DuplicateKind.KeptAtItsRing"/>),
    /// or whose own plan joins a way in there straight away, its other end reached
    /// too (<see cref="PlanStop.Duplicate"/>, flagged in GenerateRoadCore only, never by a trial, re-route or lay again): that
    /// location's centre, where the way in it duplicates is, and whether the whole road is a duplicate (<see cref="DuplicateWhole"/>).
    /// A whole duplicate is dropped, nothing replaces it; else only its stretch at that location is, and the road to its other end
    /// is searched again from that way's road (<see cref="GenerateRoad"/>). Null where none.</summary>
    [System.ThreadStatic] private static (Vector2 location, Vector2 onItsRoad, bool whole, DuplicateKind kind)? t_reEnd;

    /// <summary>How a second road at a Location already served duplicates its way in (<see cref="t_reEnd"/>): on the same side
    /// (<see cref="ReEndOnAWayIn"/>), kept at its ring beside the road serving it (<see cref="KeptAtItsRingBesideItsRoad"/>), or
    /// joining a way in straight away (<see cref="PlanStop.Duplicate"/>); or kept at its ring, meeting the road serving it farther
    /// than straight away or not at all (<see cref="Refusal.Farther"/>: searched again from that road, else it keeps its own way in).</summary>
    internal enum DuplicateKind { SameSide, KeptAtItsRing, Joining, KeptAtItsRingFarther }

    /// <summary>Whether a second road at a Location already served, its end there (<paramref name="atStart"/>) a duplicate of a way
    /// in there (on the same side, <see cref="ReEndOnAWayIn"/>; joining one straight away, <see cref="PlanStop.Duplicate"/>), is a
    /// duplicate whole: only where its other end is reached too (<see cref="EndReached"/>, as the road's plan is given it). Else
    /// only its stretch at that Location is, and the road to the other end is still built, from that Location's serving road. The
    /// one owner of that choice, both sides alike: only the duplicate part is dropped.</summary>
    internal static bool DuplicateWhole(bool atStart, bool startReached, bool endReached) => atStart ? endReached : startReached;

    /// <summary>Whether <paramref name="location"/> is a road's start's rather than its end's: the nearer of the two (a location's
    /// centre may stand off the centre the road was asked from).</summary>
    private static bool NearerItsStart(Vector2 location, Vector2 startCenter, Vector2 endCenter) =>
        (startCenter - location).sqrMagnitude <= (endCenter - location).sqrMagnitude;

    /// <summary>The refusal of a road whose way onto a location runs beside the approach already laid there (<see cref="ReEndOnAWayIn"/>).</summary>
    internal const string BesideItsApproachRefusal = "its way onto the landing beside the location's approach";

    /// <summary>Where the way in is that a road arriving at <paramref name="location"/> as <paramref name="arrival"/> duplicates, or
    /// null: where another way into that location arrives the same way (<see cref="LocationWaysIn.Joining"/>, the one owner), on that
    /// way's road (an approach's foot, where its road meets it; a road's arrival where it passes nearest). Such a road is a duplicate
    /// (<see cref="GenerateRoad"/>), never a second road on the same side: dropped
    /// whole where its other end is reached too, else only its stretch there, the road searched again from that way's road
    /// (<see cref="DuplicateWhole"/>).</summary>
    internal static Vector2? ReEndOnAWayIn(Vector2 location, LocationWaysIn.Way? arrival, RoadRules rules) =>
        LocationWaysIn.Joining(location, arrival, out Vector2 at, rules) != null ? at : null;

    /// <summary>The refusal of a road kept at a placed Location's ring beside the road already serving it (<see cref="KeptAtItsRingBesideItsRoad"/>).</summary>
    internal const string KeptAtItsRingRefusal = "kept at the location's ring, meeting the road already serving it";

    /// <summary>Where a road whose end at a placed Location (<paramref name="atStart"/>; <paramref name="centre"/>, exterior
    /// <paramref name="radius"/> as asked) is kept at its ring, no way onto its landing laid, meets the road already serving that
    /// Location: the Location reached already (<see cref="EndReached"/>, the one reached test) and the road meeting the network
    /// within its stub's reach (<see cref="StubJunction"/>, the stub <see cref="DropStubs"/> drops). Null where not. Such a
    /// stretch is no way in of its own, only a second road to the ring of a Location already served: a duplicate, as on the same
    /// side (<see cref="ReEndOnAWayIn"/>), dropped whole where its other end is reached too, else the road searched again from
    /// that junction (<see cref="DuplicateWhole"/>, <see cref="GenerateRoad"/>). A road that lays its own way onto the landing
    /// from another side is not asked: that is a way in of its own. Off where the ways-in rule is (<see cref="LocationWaysIn.On"/>).
    /// Meeting it farther along, or not at all (<paramref name="farther"/>), the road is searched again all the same, from the
    /// serving road's way in nearest where it sets off from the Location (<see cref="OnItsServingRoad"/>, from its
    /// <paramref name="arrival"/>'s outer end), never dropped whole; refused from there, it keeps its own way in, kept at its ring
    /// (<see cref="t_keepsItsOwnWayIn"/>): a duplicate is kept where the roads cannot be joined otherwise.</summary>
    internal static Vector2? KeptAtItsRingBesideItsRoad(List<Vector2> path, bool atStart, Vector2 centre, float radius, Vector2 location,
        LocationWaysIn.Way? arrival, float width, RoadRules rules, out bool farther)
    {
        farther = false;
        if (!LocationWaysIn.On(rules)) return null;
        if (StubJunction(path, atStart, rules) is Vector2 junction) return EndReached(centre, radius, rules) ? junction : null;
        if (t_keepsItsOwnWayIn || !EndReached(centre, radius, rules)
            || OnItsServingRoad(location, arrival?.Outer ?? path[atStart ? 0 : path.Count - 1], width) is not Vector2 onIt) return null;
        farther = true;
        return onIt;
    }

    /// <summary>Set while a road is searched once more (<see cref="GenerateRoad"/>): from a way in's road, a duplicate's stretch
    /// dropped, or, refused so where kept at a Location's ring meeting the road serving it farther than straight away
    /// (<see cref="KeptAtItsRingBesideItsRoad"/>), as it was first. An end kept at a ring then keeps its own way in: one search
    /// again per road, never one for each of its ends in turn.</summary>
    [System.ThreadStatic] private static bool t_keepsItsOwnWayIn;

    /// <summary>The island's start on this island worker (RouteIsland): the start Location (the spawn's, on the island holding it).
    /// Null off an island worker, and on an island
    /// with no root.</summary>
    [System.ThreadStatic] internal static Vector2? t_islandStart;

    /// <summary>Whether a road's end at <paramref name="centre"/> (exterior <paramref name="radius"/>, as asked) is a Location
    /// whose ways in are recorded and judged (LocationWaysIn): any Location, and the island's start, the edge point too
    /// (<see cref="t_islandStart"/>; the start follows the same rule). Never another
    /// junction on the network (radius 0).</summary>
    internal static bool WayEnd(Vector2 centre, float radius) =>
        radius > 0f || t_islandStart is Vector2 start && LocationKey(start) == LocationKey(centre);

    /// <summary>Where a road whose staircase onto <paramref name="location"/> was refused at every aim and start as a way in the
    /// location has (<see cref="RoadStairRuns.BesideAnApproach"/>) duplicates: as its road arrives (<see cref="ReEndOnAWayIn"/>),
    /// else the foot of the approach of that location nearest its end, the way in its staircase would have built twice. Null
    /// where none; else the road is dropped (<see cref="GenerateRoad"/>).</summary>
    private static Vector2? WayInRefused(Vector2 location, bool atStart, List<RoadSpatialGrid.PlannedPath> plans, RoadRules rules)
    {
        if (ReEndOnAWayIn(location, ArrivalAt(location, atStart, plans, new(), null), rules) is Vector2 on) return on;
        var (points, _, _) = Flatten(plans);
        if (points.Count == 0) return null;
        Vector2 end = points[atStart ? 0 : points.Count - 1];
        Vector2? best = null;
        foreach (LocationWaysIn.Way way in LocationWaysIn.There(location))
            if (way.Approach is StairRun run && RoadStairRuns.RoadEndOf(run, location) is var foot
                && (best == null || Vector2.Distance(foot, end) < Vector2.Distance(best.Value, end)))
                best = foot;
        return best;
    }

    /// <summary>The staircase a road lays onto its location at its start or end: its way onto a placed location's landing. Null where none.</summary>
    private static RoadStairSpan? StairsAt(List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)> entries,
        PlacedLocation? placedLocation)
    {
        return placedLocation != null && entries.Find(e => e.placedLocation == placedLocation).stairs is RoadStairSpan entry ? entry : null;
    }

    /// <summary>How a road arrives at <paramref name="location"/> at its start or end (<see cref="LocationWaysIn.Way"/>): its staircase
    /// there where it lays one (<see cref="StairsAt"/>), else its road with its road onto a placed location's landing, over its last
    /// stretch.</summary>
    private static LocationWaysIn.Way? ArrivalAt(Vector2 location, bool atStart, List<RoadSpatialGrid.PlannedPath> plans,
        List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)> entries, PlacedLocation? placedLocation)
    {
        if (StairsAt(entries, placedLocation) is RoadStairSpan stairs) return LocationWaysIn.Of(stairs.Plan, location);
        var (points, heights, _) = Flatten(plans);
        if (points.Count == 0) return null;
        var line = new List<Vector2>(points);
        var hs = new List<float>(heights);
        if (atStart) { line.Reverse(); hs.Reverse(); }
        if (placedLocation != null && entries.Find(e => e.placedLocation == placedLocation).road is RoadSpatialGrid.PlannedPath entry && entry.Points.Count > 0)
        {
            bool fromEnd = Vector2.Distance(entry.Points[0], line[line.Count - 1]) <= Vector2.Distance(entry.Points[entry.Points.Count - 1], line[line.Count - 1]);
            for (int k = 0; k < entry.Points.Count; k++)
            {
                int i = fromEnd ? k : entry.Points.Count - 1 - k;
                line.Add(entry.Points[i]);
                hs.Add(entry.Heights[i]);
            }
        }
        return LocationWaysIn.Of(line, hs, location);
    }

    /// <summary>Whether a road refused at <paramref name="at"/> (null or empty where its refusal does not say) may yet be built
    /// ending at the grade's stand-off instead of the MWL stand-off at <paramref name="bandedEnds"/>: refused where it does not
    /// say, or somewhere on the stretch the grade's stand-off gives up (within it of a banded end's place, and a path cell). A
    /// refusal elsewhere on the road is the same refusal searched again.</summary>
    internal static bool RefusedAtABandedEnd(IReadOnlyList<Vector2>? at, IReadOnlyList<(Vector2 centre, float graded)>? bandedEnds)
    {
        if (at == null || at.Count == 0 || bandedEnds == null) return true;
        foreach (var (centre, graded) in bandedEnds)
            foreach (Vector2 p in at)
                if ((p - centre).sqrMagnitude <= (graded + ReachPastEdge) * (graded + ReachPastEdge)) return true;
        return false;
    }

    /// <summary>The stand-off radius (<see cref="StandOffRadius"/>) at the ground along <paramref name="dir"/>: the first path cell
    /// out from the ring (<see cref="ReachPastEdge"/>) where the ground is low enough under the location for its own stand-off to
    /// fall inside it. A march, not a fixed point, so ground steeper than the grade cap still gives the nearest such cell; never
    /// past the stand-off from height 0.</summary>
    private static float StandOffOnGround(Vector2 centre, float ring, float locationLevel, Vector2 dir, WorldGenerator world)
    {
        float limit = StandOffRadius(ring, locationLevel, 0f);
        for (float r = ring; r < limit; r += ReachPastEdge)
        {
            Vector2 at = centre + dir * r;
            if (StandOffRadius(ring, locationLevel, GroundBeforeRoads(at.x, at.y, world)) <= r) return r;
        }
        return limit;
    }

    /// <summary>The stand-off radius kept per location (<see cref="LocationKey"/>) for the reached test's reach (<see cref="FallbackReach"/>):
    /// the largest of the grade's round the location (eight bearings, read once) and of every road end trimmed to it
    /// (<see cref="OffLevelStandOff"/>). The grade's, the outermost a road's end may stand at, so an end at the MWL stand-off
    /// (<see cref="StandOffPastRing"/>) and one at the grade's alike are in reach.</summary>
    private static readonly StagedMap<(float, float), float> m_standOffRadius = new();

    private static float CompassStandOff(Vector2 centre, float ring, float locationLevel, WorldGenerator world)
    {
        float most = ring;
        for (int i = 0; i < 8; i++)
        {
            float a = i * 45f * Mathf.Deg2Rad;
            most = Mathf.Max(most, StandOffOnGround(centre, ring, locationLevel, new Vector2(Mathf.Sin(a), Mathf.Cos(a)), world));
        }
        return most;
    }

    /// <summary>
    /// How much farther out than its ring (<see cref="KeepOutEdge"/>) a road arriving from <paramref name="toward"/> (where it
    /// crosses the ring, <see cref="RingCrossing"/>) ends at a custom location that stands its road's end off
    /// (<see cref="StandOffLevel"/>): the end on that bearing at the MWL stand-off (<see cref="StandOffInBand"/>), else
    /// (none there, or the road searched again without it) its stand-off at the ground (<see cref="StandOffOnGround"/>), that
    /// one kept where nearer than the MWL stand-off (a small rise); the grade's kept for the reached test (<see cref="m_standOffRadius"/>).
    /// 0 for every other location.
    /// </summary>
    internal static float OffLevelStandOff(Vector2 centre, float radius, Vector2 toward, RoadRules rules)
    {
        var world = GenerationWorld;
        if (world == null || StandOffLevel(centre, radius, rules) is not float locationLevel) return 0f;
        float ring = KeepOutEdge(centre, radius, RoadConstants.RoadWidth);
        Vector2 dir = toward - centre;
        dir = dir.sqrMagnitude < 1e-4f ? new Vector2(0f, 1f) : dir.normalized;
        float graded = StandOffOnGround(centre, ring, locationLevel, dir, world), at = graded;
        if (!t_noStandOffBand && BandBefore(ring, graded) && StandOffInBand(centre, radius, ring, dir, world, rules) is float near)
        {
            at = near;
            (t_bandedEnds ??= new()).Add((centre, graded));
        }
        m_standOffRadius.AddOrUpdate(LocationKey(centre), _ => Mathf.Max(CompassStandOff(centre, ring, locationLevel, world), graded), (_, old) => Mathf.Max(old, graded));
        return at - ring;
    }

    /// <summary>Where a road's path first stands outside the ring of radius <paramref name="ring"/> round
    /// <paramref name="centre"/>, from its start (<paramref name="fromStart"/>) or its end: the bearing the trim cuts it on. The
    /// search starts at the location's centre (or its ground), so the path's own end gives no bearing. The path's far end where
    /// none does.</summary>
    internal static Vector2 RingCrossing(List<Vector2> path, Vector2 centre, float ring, bool fromStart)
    {
        for (int k = 0; k < path.Count; k++)
        {
            Vector2 q = path[fromStart ? k : path.Count - 1 - k];
            if ((q - centre).sqrMagnitude > ring * ring) return q;
        }
        return path[fromStart ? path.Count - 1 : 0];
    }

    /// <summary>Whether network at <paramref name="q"/> (height <paramref name="h"/>) stands where a road to a custom location
    /// standing its end off (<paramref name="location"/>, its <see cref="StandOffLevel"/>) ends (<see cref="StandOffRadius"/>): within
    /// a path cell of it, or, where that lies past the MWL stand-off, at the MWL stand-off's end on its bearing
    /// (<see cref="AtBandEnd"/>, the trim's own owner). True for every other location (<paramref name="locationLevel"/> null).</summary>
    private static bool AtStandOff(Vector2 flat, float radius, float? locationLevel, Vector2 q, float h, RoadRules rules)
    {
        if (locationLevel is not float own) return true;
        float ring = KeepOutEdge(flat, radius, RoadConstants.RoadWidth), graded = StandOffRadius(ring, own, h), d = Vector2.Distance(q, flat);
        return FloatBits.Abs(d - graded) <= ReachPastEdge
            || BandBefore(ring, graded) && AtBandEnd(flat, radius, ring, q, d, rules);
    }

    /// <summary>The one ring test of network at <paramref name="q"/> (height <paramref name="h"/>) at a location reached off its
    /// level (at a prepared ring on the first attempt too, or a custom location standing its end off, <paramref name="locationLevel"/> its
    /// <see cref="StandOffLevel"/>): at its stand-off (<see cref="AtStandOff"/>, the cheap test first), within the ring's height range
    /// (<see cref="RingLevel"/>) where not standing below a higher custom location, and not behind a ridge
    /// from it (<see cref="BehindRidge"/>), both read from the network's own height. Asked by the reached test
    /// (<see cref="Reached"/>) and by the refusal of a road's end (<see cref="EndNotLevel"/>) alike, so a road the fallback
    /// commits is never left unserved.</summary>
    private static bool OffLevelAt(Vector2 flat, float radius, float? locationLevel, Vector2 q, float h, RoadRules rules) =>
        AtStandOff(flat, radius, locationLevel, q, h, rules) && RingLevel(flat, radius, q, h, rules) && !BehindRidge(flat, radius, q, h, rules);

    /// <summary>How far past the ring the network is looked for at a location on the fallback (<see cref="ReachPastEdge"/>); for a
    /// custom location standing its end off (<paramref name="locationLevel"/>, its <see cref="StandOffLevel"/>) out to its kept stand-off
    /// (<see cref="m_standOffRadius"/>) and a path cell.</summary>
    private static float FallbackReach(Vector2 flat, float radius, float? locationLevel)
    {
        float ring = KeepOutEdge(flat, radius, RoadConstants.RoadWidth);
        var world = GenerationWorld;
        if (locationLevel is not float own || world == null) return ring + ReachPastEdge;
        return m_standOffRadius.GetOrAdd(LocationKey(flat), _ => CompassStandOff(flat, ring, own, world)) + ReachPastEdge;
    }

    /// <summary>How many locations the network reaches only off their level, on the fallback (<see cref="ReachOffLevel"/>).</summary>
    private static int m_reachedOffLevel;
    /// <summary>For tests and the summary: locations reached off level this generation.</summary>
    internal static int ReachedOffLevelCount => m_reachedOffLevel;

    /// <summary>Whether the location at <paramref name="centre"/> (<paramref name="prefab"/>, null where not known) may fall
    /// back to a road ending off its level (<see cref="ReachOffLevel"/>): not a vanilla location in the Mountains, where it is reached at
    /// height or not at all (its approach staircase or its landing), a custom location excepted (<see cref="IsModLocation"/>); not a boss's entrance (<see cref="OwnLandingOnly"/>), reached
    /// only on its own landing; not a location with a door (a crypt, <see cref="PlacedLocationShape.DoorLandings"/>), reached only
    /// at its door.</summary>
    internal static bool OffLevelAllowed(Vector2 centre, string? prefab, RoadRules rules)
    {
        if (prefab != null && (OwnLandingOnly(prefab) || PlacedLocationShape.ReachedOnlyAtADoor(prefab))) return false;
        if (PlacedLocations.TryGetReady(centre, out PlacedLocation placed)
            && (OwnLandingOnly(placed.Record.Prefab) || PlacedLocationShape.ReachedOnlyAtADoor(placed.Record.Prefab))) return false;
        var world = GenerationWorld;
        if (world == null) return false;
        return RoadRules.For(RoadBiome.OfLocation(world, centre)).KeepsOffLevel || IsModLocation(prefab, rules);
    }

    /// <summary>A location mod's location (<see cref="IsCustomLocation"/>: registered through the API or named in the CustomLocations
    /// config, never one of the vanilla names in <see cref="LocationPriorities"/>), in any biome. It is the one Mountains location
    /// that may fall back to a road ending off its level, and wherever it is reached without its height (every biome) its
    /// road's end stands off from its own level (<see cref="StandOffLevel"/>). The fallback keeps every protection of
    /// <see cref="ReachOffLevel"/> (<see cref="BehindRidge"/>, the earthwork cap, the grade cap).</summary>
    private static bool IsModLocation(string? name, RoadRules rules) =>
        name != null && !LocationPriorities.ContainsKey(name) && IsCustomLocation(name, rules);

    /// <summary>
    /// The fallback for a location its first attempt, at height, left unserved: tried again without height
    /// (<see cref="HeightNeeded"/> false for it alone), by <paramref name="attempt"/>: a road ending at its
    /// ring within two junction steps of its level (RingLevel), or at a custom location's stand-off. Asked only of a location the network does not reach at height and that may fall back
    /// (<see cref="OffLevelAllowed"/>); first whether the network already there reaches it off level, no road needed. True
    /// where the location is reached that way: it stays without height for the rest of the generation (the count, a later
    /// road's stub), counted and logged ("reached off level"). Otherwise it needs height again, and is unserved; where only
    /// network behind a ridge from it was in reach (<see cref="BehindRidge"/>), counted and logged as that ("behind a ridge").
    /// </summary>
    internal static bool ReachOffLevel(string name, Vector3 position, float radius, Func<bool> attempt, RoadRules rules)
    {
        var centre = new Vector2(position.x, position.z);
        if (radius <= 0f || !OffLevelAllowed(centre, name, rules) || Reached(centre, radius, rules, name)) return false;
        (float, float) key = LocationKey(centre);
        if (m_offLevel.TryAdd(key, true)) ReachedChanged();
        NoteCustomLocation(name, position, rules);
        IslandNetworkChanged();
        if (Reached(centre, radius, rules, name) || attempt() && Reached(centre, radius, rules, name))
        {
            if (CountsShown) System.Threading.Interlocked.Increment(ref m_reachedOffLevel);
            if (Tally is IslandTally t) System.Threading.Interlocked.Increment(ref t.ReachedOffLevel);
            string prefab = PlacedLocations.TryGetReady(centre, out PlacedLocation placed) ? placed.Record.Prefab : name;
            string off = ArrivalOffset(centre, radius) is (float locationLevel, float offset) ? FormattableString.Invariant($", the network {offset:+0.0;-0.0} m off its level ({locationLevel:F1} m)") : "";
            Log.LogDebug(FormattableString.Invariant($"  reached off level: {prefab} at ({position.x:F0}, {position.z:F0}){off}"));
            return true;
        }
        // Network off the side a location is entered from is not in its reach (PlacedLocation.OnEntranceSide).
        Func<Vector2, float, bool> inReach = PlacedLocations.TryGetReady(centre, out PlacedLocation placedLocation)
            ? (q, h) => placedLocation.OnEntranceSide(q) && RingLevel(centre, radius, q, h, rules)
            : (q, h) => RingLevel(centre, radius, q, h, rules);
        if (NetworkNear(centre, KeepOutEdge(centre, radius, RoadConstants.RoadWidth) + ReachPastEdge, inReach, true))
        {
            if (CountsShown) System.Threading.Interlocked.Increment(ref m_behindRidge);
            if (Tally is IslandTally t) System.Threading.Interlocked.Increment(ref t.BehindRidge);
            Log.LogDebug(FormattableString.Invariant($"  behind a ridge: {name} at ({position.x:F0}, {position.z:F0}), the network in reach ends behind ground over {RidgeRise(rules):F0} m above it and the location: unserved"));
        }
        if (m_offLevel.TryRemove(key)) ReachedChanged();
        IslandNetworkChanged();
        return false;
    }

    /// <summary>How many locations the fallback left unserved because the network in their reach ends behind a ridge from them
    /// (<see cref="ReachOffLevel"/>, <see cref="BehindRidge"/>).</summary>
    private static int m_behindRidge;
    /// <summary>For tests and the summary: locations left unserved behind a ridge this generation.</summary>
    internal static int BehindRidgeCount => m_behindRidge;

    /// <summary>
    /// How far the ground between a road's end and the location it reaches off level may rise over both of them
    /// (<see cref="RidgeOver"/>) before the end is behind a ridge from the location and does not reach it (<see cref="BehindRidge"/>).
    /// For example, a road ending 42 m off Mistlands_DvergrTownEntrance2 at (1344, 7168), at 46.4 m, behind a ridge 61.6 m
    /// high, the entrance at 36.1 m beyond it, is stranded on the wrong side of the ridge (15.2 m over the end, on the ground in
    /// the game). A climb up to a location higher than the end, which the player sees from the road, rises no higher than the
    /// location: 0 m over both, however high the location, and is kept. The most ground a road is cut through
    /// (<see cref="ShapedLimit"/>: the earthwork cap, 8 m, never past what the terrain moves); a rise past it between the end
    /// and the location is ground no road could have been carried through, the location on its other side. Measured offline on eight worlds' fallbacks (143 arrivals): that ridge 15.6 m,
    /// then none over 7.2 m.
    /// </summary>
    internal static float RidgeRise(RoadRules rules) => rules.ShapedLimit;
    /// <summary>The ground over the first metres from a road's end is not read for a ridge: the road's own half-width
    /// (<see cref="RoadWidth"/>) and the blend past its edge (<see cref="RoadConstants.TerrainBlendMargin"/>), where its cut or
    /// fill, not the ground, decides.</summary>
    internal static float RidgePastEnd => RoadConstants.RoadWidth / 2f + RoadConstants.TerrainBlendMargin;

    /// <summary>
    /// How far the highest ground on the straight line from <paramref name="end"/> (a road's end, at
    /// <paramref name="endHeight"/>) to <paramref name="location"/> (the location's landing or edge, at <paramref name="locationHeight"/>)
    /// rises over the higher of the two, read every metre on <paramref name="ground"/> from <see cref="RidgePastEnd"/> on; 0 or
    /// less where nothing stands over them. The one measure of a ridge between them (<see cref="BehindRidge"/>).
    /// </summary>
    internal static float RidgeOver(Vector2 end, float endHeight, Vector2 location, float locationHeight, Func<Vector2, float> ground)
    {
        float length = Vector2.Distance(end, location), peak = float.NegativeInfinity;
        int steps = Mathf.Max(1, Mathf.CeilToInt(length));
        for (int i = 0; i <= steps; i++)
            if (length * i / steps >= RidgePastEnd) peak = Mathf.Max(peak, ground(Vector2.Lerp(end, location, (float)i / steps)));
        return float.IsNegativeInfinity(peak) ? 0f : peak - Mathf.Max(endHeight, locationHeight);
    }

    /// <summary>
    /// Whether network at <paramref name="at"/> (its height <paramref name="height"/>) is behind a ridge from the location at
    /// <paramref name="centre"/> (exterior <paramref name="radius"/>, as asked): the ground on the line to the location's landing
    /// (placed first) or to its edge on that side, at its arrival height (<see cref="ArrivalHeight"/>), rises more than
    /// <see cref="RidgeRise"/> over both (<see cref="RidgeOver"/>), on the ground as locations leave it
    /// (<see cref="GroundBeforeRoads(WorldGenerator)"/>). The one test wherever a ring end
    /// off level is otherwise accepted: by the reached test (<see cref="Reached"/>) and the refusal of a road's end
    /// (<see cref="EndNotLevel"/>).
    /// </summary>
    internal static bool BehindRidge(Vector2 centre, float radius, Vector2 at, float height, RoadRules rules)
    {
        var world = GenerationWorld;
        if (world == null || radius <= 0f || ArrivalHeight(centre, radius, at) is not float level) return false;
        Vector2 to;
        if (PlacedLocations.TryGetReady(centre, out PlacedLocation placed)) to = placed.Aim.Landing;
        else
        {
            to = EdgeToward(centre, radius, at);
        }
        return RidgeOver(at, height, to, level, GroundBeforeRoads(world)) > RidgeRise(rules);
    }

    /// <summary>Whether a road's end at the location at <paramref name="centre"/> (exterior <paramref name="radius"/>, as
    /// asked) is already reached by other network, so the road's own stub there may be dropped (<see cref="DropStubs"/>):
    /// the one reached test (<see cref="Reached"/>), with the location's name, so a boss's entrance not placed first keeps its
    /// own stub. An end with no location (radius 0) is a junction on the network. The one owner of what counts as reached (docs/OWNERS.md).</summary>
    internal static bool EndReached(Vector2 centre, float radius, RoadRules rules) =>
        radius <= 0f || RoadSpatialGrid.IsInitialized && Reached(centre, radius, rules, LocationPrefabLevelling.PrefabAt(centre));

    /// <summary>The location at <paramref name="centre"/> (exterior <paramref name="radius"/>) a road's search may leave or enter
    /// through its own footprint (RoadLocationProtection.Targets, by identity), or null: none for an end that is no location (radius
    /// 0), nor for a location searched to its doors (<paramref name="door"/>) whose ring stands outside its whole footprint and
    /// clearance (placed first, not on the preload list, or keeping its whole footprint).</summary>
    private static Vector2? SearchedInto(Vector2 centre, float radius, float width, bool placed, bool door) =>
        radius > 0f && !(door && KeepOutEdge(centre, radius, width, placed) >= RoadLocationProtection.RadiusAt(centre, radius) + RoadLocationProtection.Clearance(width))
            ? centre : null;

    /// <summary>Whether road or a staircase's walked piece (its walking surface, <see cref="RoadStairRuns.Surface"/>) lies
    /// within <paramref name="reach"/> of <paramref name="at"/>, level with <paramref name="level"/> (within
    /// <see cref="ReachRise"/>; at any height where it is not known): the network a location is reached by. The one height
    /// guard for every location, placed first or not. The level is the one the network must meet where it stands (a
    /// location's ground at its edge on that side, <see cref="ArrivalHeight"/>).</summary>
    private static bool NetworkNear(Vector2 at, float reach, Func<Vector2, float>? level)
    {
        if (level == null)
            return RoadSpatialGrid.TryGetRoadWithin(at, reach, out _)
                || StairStructures.PiecesNear(new Vector3(at.x, 0f, at.y), reach).Exists(p => p.Kind != StructurePieceKind.StairSupport);
        return NetworkNear(at, reach, (q, h) => FloatBits.Abs(h - level(q)) <= ReachRise, false);
    }

    /// <summary><see cref="NetworkNear(Vector2, float, Func{Vector2, float})"/> for network a test <paramref name="accepts"/> where it stands
    /// (its point and its height): level with the location, road only; or on the fallback not behind a ridge from it
    /// (<see cref="BehindRidge"/>), with <paramref name="paintToo"/> the same network as at any height, a ford's painted points
    /// as well (<see cref="RoadSpatialGrid.TryGetRoadWithin"/>: Bonemass and a sunken crypt, reached over a ford).</summary>
    private static bool NetworkNear(Vector2 at, float reach, Func<Vector2, float, bool> accepts, bool paintToo)
    {
        foreach (RoadSpatialGrid.RoadPoint q in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(at.x, 0f, at.y), reach))
            if ((paintToo ? q.Walked : q.IsRoad) && (q.p - at).sqrMagnitude <= reach * reach && accepts(q.p, q.h)) return true;
        return StairStructures.PiecesNear(new Vector3(at.x, 0f, at.y), reach).Exists(p => p.Kind != StructurePieceKind.StairSupport
            && accepts(new Vector2(p.Position.x, p.Position.z), RoadStairRuns.Surface(p)));
    }

    /// <summary>For the reports (an unreached location's line): the height the location is arrived at
    /// (a placed location's landing ground, else <see cref="ArrivalHeight"/>) and how far over (+) or under (-) it the network
    /// within the location's reach comes nearest to level, road or a staircase's walked piece; offset null where no network is
    /// in reach. Null where the location's height is not known.</summary>
    internal static (float locationLevel, float? offset)? ArrivalOffset(Vector2 flat, float radius)
    {
        if (radius <= 0f || !RoadSpatialGrid.IsInitialized) return null;
        Vector2 at;
        float reach;
        float? height;
        if (PlacedLocations.TryGetReady(flat, out PlacedLocation placed))
        {
            at = placed.Aim.Landing;
            reach = LandingReach;
            height = placed.LandingHeight;
        }
        else
        {
            at = flat;
            reach = KeepOutEdge(flat, radius, RoadConstants.RoadWidth) + ReachPastEdge;
            height = ArrivalHeight(flat, radius, flat);
        }
        if (height is not float locationLevel) return null;
        Func<Vector2, float> level = ArrivalLevelFrom(flat, radius) ?? (_ => locationLevel);
        float? best = null;
        void Offer(Vector2 q, float h) { float off = h - level(q); if (best == null || FloatBits.Abs(off) < FloatBits.Abs(best.Value)) best = off; }
        foreach (var (q, h) in RoadsNear(at, reach)) Offer(q, h);
        foreach (StructurePiece p in StairStructures.PiecesNear(new Vector3(at.x, 0f, at.y), reach))
            if (p.Kind != StructurePieceKind.StairSupport && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) <= reach)
                Offer(new Vector2(p.Position.x, p.Position.z), RoadStairRuns.Surface(p));
        return (locationLevel, best);
    }

    /// <summary>How near a placed location's landing the network must come to reach it: the road onto it keeps
    /// its own reach (half its width and its blend) off the entrance's pit, so it stops a few metres short
    /// of the shape's landing point (4.8 m on the test cave). 10 m (one reach, also how near a passing road must come to serve a Location so it needs no spur of its own, <see cref="ServesAcross"/>).</summary>
    public const float LandingReach = 10f;

    /// <summary>For an unreached placed location's line: how near the network comes to its landing.</summary>
    private static string NearestToLanding(PlacedLocation placedLocation)
    {
        Vector2 landing = placedLocation.Shape.Landing;
        float road = RoadSpatialGrid.IsInitialized && RoadSpatialGrid.TryGetRoadWithin(landing, 200f, out Vector2 r) ? Vector2.Distance(r, landing) : float.PositiveInfinity;
        float stair = float.PositiveInfinity;
        foreach (StructurePiece p in StairStructures.PiecesNear(new Vector3(landing.x, 0f, landing.y), 200f))
            if (p.Kind != StructurePieceKind.StairSupport) stair = Mathf.Min(stair, Vector2.Distance(new Vector2(p.Position.x, p.Position.z), landing));
        return FormattableString.Invariant($"; placed first, its landing ({landing.x:F1}, {landing.y:F1}): nearest road {road:F1} m, nearest stair piece {stair:F1} m");
    }

    /// <summary>Whether <paramref name="prefab"/> is reached only by a road onto its own landing (a boss's entrance), not by a
    /// road passing within reach of it.</summary>
    internal static bool OwnLandingOnly(string prefab) => LocationRules.For(prefab).OwnLandingOnly;

    /// <summary>Whether the network comes onto a placed location's landing: a road or staircase was carried on
    /// onto it (<see cref="PlacedLocations.MarkLanded"/>: laid to its landing's level ground, <see cref="PlacedLocationShape.Aims"/>),
    /// or road or a staircase's walked piece is near the shape's landing point, level with the ground there
    /// (<see cref="NetworkNear"/>, as every other location: without a height guard network 20-45 m under a landing counted
    /// it reached). The one owner of what counts as reached (docs/OWNERS.md).</summary>
    internal static bool LandingReached(PlacedLocation placedLocation) =>
        PlacedLocations.Landed(placedLocation.Centre) || ReachedTarget(placedLocation) != null;

    /// <summary>
    /// A way onto <paramref name="placedLocation"/>'s landing just laid (a road or a staircase onto it, <paramref name="arrival"/> the
    /// landing it was planned onto, none at a Location without entrances), planned to end on its landing's level ground at
    /// <paramref name="end"/> (the way in's end, the staircase's end at the Location): the Location landed
    /// (<see cref="PlacedLocations.MarkLanded"/>) and its arrival recorded for the log (EntranceArrivals.Laid, with its rung from
    /// <paramref name="rungs"/>) only where the network as built is there, level with the Location's ground (<see cref="NetworkNear"/>,
    /// the reached test's own reach and rise, LandingReach and ReachRise; a wade's painted bed is built road too, as a sunken crypt's
    /// way in over its ford is): what is reached is read from what was built, never from
    /// the plan's record of its end: a staircase's plan can record its end at the landing while its pieces,
    /// and the road, stop short of and under it.
    /// </summary>
    /// <param name="width">How wide the way onto the landing is (its road's, its staircase's, RoadStairRuns.WidthOf; 0: the road
    /// width): the walk-on corridor from a fallback landing to an entrance (WalkOn) is as wide.</param>
    internal static void LandedAsBuilt(PlacedLocation placedLocation, EntranceArrivals.Arrival? arrival, Vector2 end,
        List<(PlacedLocation placedLocation, string rung)>? rungs, float width = 0f)
    {
        float level = placedLocation.Ground(end.x, end.y);
        if (!NetworkNear(end, LandingReach, (_, h) => FloatBits.Abs(h - level) <= ReachRise, true))
        {
            PlacedLocationShape target = arrival?.Target ?? placedLocation.Shape;
            EntranceArrivals.Failed(placedLocation, FormattableString.Invariant(
                $"{EntranceArrivals.Name(target)}: its way onto the landing, laid to ({end.x:F1}, {end.y:F1}), does not reach it as built"));
            return;
        }
        PlacedLocations.MarkLanded(placedLocation.Centre);
        string? rung = rungs?.Find(r => ReferenceEquals(r.placedLocation, placedLocation)).rung;
        EntranceArrivals.Laid(placedLocation, arrival, rung);
        // Landed on its fallback, a Location with an entrance gets the walk on to it kept clear of rock.
        if (arrival != null && arrival.Target.Entrance < 0 && placedLocation.Entrances.Count > 0)
            WalkOn.Record(placedLocation, end, width > 0f ? width : RoadConstants.RoadWidth, 0f, "fallback", RoadsLog);
    }

    /// <summary>A road's end kept at <paramref name="location"/>'s ring on <paramref name="rung"/> (none of its ways
    /// onto a landing laid there) gets the walk on to its entrance, or to its ring, kept clear of rock (WalkOn.Record): from the end
    /// the ring's verdicts judge (<see cref="RoadEnd"/>), as wide as the road there or its staircase (RoadStairRuns.WidthOf), the
    /// ring the ground the Location shapes (RoadLocationProtection.ArrivalRadiusAt of the road's own radius at that end).</summary>
    private static void WalkOnAtRing(PlannedRoad road, PlacedLocation location, string rung)
    {
        if (rung == "unreached") return;
        bool atStart = (road.StartCenter - location.Centre).sqrMagnitude <= (road.EndCenter - location.Centre).sqrMagnitude;
        if (RoadEnd(atStart, road.Path, road.Plans, road.Stairs, road.Crossings) is not { } end) return;
        float width = end.onStairs != null ? RoadStairRuns.WidthOf(end.onStairs.Plan) : road.Ends.Width;
        float radius = atStart ? road.Ends.StartRadius : road.Ends.EndRadius;
        WalkOn.Record(location, end.end, width, RoadLocationProtection.ArrivalRadiusAt(location.Centre, radius), rung, RoadsLog);
    }

    /// <summary>Where a way onto <paramref name="placedLocation"/>'s landing was planned to end on it: its road's end, else its
    /// staircase's end, nearer the Location's centre; with neither (the road ended where a staircase climbing less than a player's
    /// height would have started, PlanEntryFrom), its own end there, of <paramref name="path"/>'s.</summary>
    internal static Vector2 EntryEnd(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs,
        IReadOnlyList<Vector2>? path = null)
    {
        Vector2 c = placedLocation.Centre;
        Vector2 Nearer(Vector2 a, Vector2 b) => (a - c).sqrMagnitude <= (b - c).sqrMagnitude ? a : b;
        if (road != null && road.Points.Count > 0) return Nearer(road.Points[0], road.Points[road.Points.Count - 1]);
        if (stairs != null) return Nearer(stairs.FromPoint, stairs.ToPoint);
        return path != null && path.Count > 0 ? Nearer(path[0], path[path.Count - 1]) : c;
    }

    /// <summary>Whether the network is near <paramref name="target"/>'s landing, level with its ground
    /// there (<see cref="NetworkNear"/>: road or a staircase's walked piece within LandingReach, within ReachRise), on its way in where
    /// its way in comes from its entrance side only (<see cref="PlacedLocationShape.OnTheWayIn"/>); a Location without entrances at its
    /// one landing's height. Network within the reach of a landing (not on a levelled area) serves it only across a gap a player
    /// walks and sees the Location over (<see cref="ServesAcross"/>): a passing road the Location needs no spur of its own from.
    /// The one test <see cref="ReachedTarget"/> asks of each target.</summary>
    private static bool Reaches(PlacedLocation placedLocation, PlacedLocationShape target)
    {
        // Where the target says network arrives on it (PlacedLocationShape.Arrives, as PlacedLocationShape.Ends picks the ends a way in
        // is laid to): its levelled ground level with it, or within the network's reach of its landing on its way in.
        var (centre, reach) = target.ArrivalDisc();
        if (target.LevelledArea) return NetworkNear(centre, reach, target.Arrives, false);
        return NetworkNear(centre, reach, (q, h) => target.Arrives(q, h) && ServesAcross(placedLocation, target, q, h), false);
    }

    /// <summary>
    /// Whether network at <paramref name="q"/> (its walked surface at <paramref name="h"/>), within the reach of
    /// <paramref name="target"/>'s landing (its door, else its landing point), serves the Location there, so the Location needs no
    /// spur of its own (the short spur rule):
    /// <list type="bullet">
    /// <item>walkable: the landing's ground is a step from the network's surface (<see cref="StairLayout.Walkable"/>, the one owner
    /// of a walker's step; as <see cref="Reached(Vector2, Func{Vector2, bool})"/> serves a plain point);</item>
    /// <item>dry: the ground between, read every <see cref="WalkOn.Step"/> past the network's own reach
    /// (<see cref="RidgePastEnd"/>: its cut or fill decides there), is dry (<see cref="RoadWater.BuiltDry(float, float)"/>, off a
    /// river's core);</item>
    /// <item>visible: from a player's eye over the network (<see cref="RoadRockPolicy.PlayerHeight"/>), at least one of the
    /// Location's own built pieces (<see cref="LocationRock.Built"/>) is in sight (<see cref="SeesAPiece"/>).</item>
    /// </list>
    /// Network on the landing already (within <see cref="WalkOn.Step"/> of it, as the walk on reads it) has no gap: only the step.
    /// Nothing is ever removed to make the Location visible. The ground read is the Location's as placed
    /// (<see cref="PlacedLocation.Ground"/>, as the walk on reads it); rocks not yet known (a world's own boulders) are not read.
    /// </summary>
    internal static bool ServesAcross(PlacedLocation placedLocation, PlacedLocationShape target, Vector2 q, float h)
    {
        Vector2 at = target.Door ?? target.Landing;
        Func<float, float, float> ground = placedLocation.Ground;
        if (!StairLayout.Walkable(ground(at.x, at.y), h)) return false;
        float gap = Vector2.Distance(q, at);
        if (gap <= WalkOn.Step) return true;
        var world = GenerationWorld;
        int n = Mathf.CeilToInt(gap / WalkOn.Step);
        for (int i = 0; i <= n; i++)
        {
            if (gap * i / n < RidgePastEnd) continue;
            Vector2 p = Vector2.Lerp(q, at, (float)i / n);
            float g = ground(p.x, p.y);
            float river = 0f;
            if (world != null) river = RoadWater.RiverAt(world, p);
            if (!RoadWater.BuiltDry(g, river)) return false;
        }
        return SeesAPiece(placedLocation, q, h + RoadRockPolicy.PlayerHeight);
    }

    /// <summary>Whether, from an eye at <paramref name="eye"/> over <paramref name="from"/>, any of
    /// <paramref name="placedLocation"/>'s own built pieces (<see cref="LocationRock.Built"/>, its record's) is in sight: the line to
    /// the top of its box (its middle, <see cref="LocationRock.MaxY"/>) passes over the Location's ground as placed, read every
    /// <see cref="WalkOn.Step"/> past the network's own reach (<see cref="RidgePastEnd"/>; <see cref="WalkOn.TerrainBlocks"/>, the one
    /// line of sight over the ground), and through none of the rocks the Location keeps (<see cref="LocationRock.KeptAt"/>, the one
    /// owner of which rocks it keeps; <see cref="LocationRock.Blocks"/>). Its other pieces never stand in the way: they are the
    /// Location seen. None where it has no built piece.</summary>
    internal static bool SeesAPiece(PlacedLocation placedLocation, Vector2 from, float eye)
    {
        PlacedLocationRecord record = placedLocation.Record;
        List<LocationRock>? kept = null;
        foreach (LocationRock rock in record.Rocks)
            if (!rock.Built && rock.KeptAt(record.Centre, record.RockRadius, record.KeepSmallRocks, out _)) (kept ??= new()).Add(rock);
        var points = new List<Vector2>();
        var heights = new List<float>();
        foreach (LocationRock piece in record.Rocks)
        {
            if (!piece.Built) continue;
            float length = Vector2.Distance(from, piece.At);
            int n = Mathf.Max(1, Mathf.CeilToInt(length / WalkOn.Step));
            points.Clear(); heights.Clear();
            for (int i = 0; i <= n; i++)
            {
                Vector2 p = Vector2.Lerp(from, piece.At, (float)i / n);
                points.Add(p);
                heights.Add(length * i / n < RidgePastEnd ? float.NegativeInfinity : placedLocation.Ground(p.x, p.y));
            }
            if (WalkOn.TerrainBlocks(points, heights, eye, piece.MaxY) != null) continue;
            bool blocked = false;
            if (kept != null)
                for (int i = 1; i < n && !blocked; i++)
                {
                    float y = Mathf.Lerp(eye, piece.MaxY, (float)i / n);
                    foreach (LocationRock rock in kept)
                        if (rock.Blocks(points[i], y)) { blocked = true; break; }
                }
            if (!blocked) return true;
        }
        return false;
    }

    /// <summary>Which of a placed location's landings the network is near, level with its ground (<see cref="NetworkNear"/>, as
    /// <see cref="LandingReached"/>): the first of its targets (PlacedLocation.Targets: its entrances, then its fallback), or its
    /// one landing; null for none. A landing whose way in comes from its entrance side only (<see cref="PlacedLocationShape.OnTheWayIn"/>:
    /// within LandingReach, outside its door) is reached by network there only, as its way in is laid: a road ending beside a cave's mouth is not at it.</summary>
    internal static PlacedLocationShape? ReachedTarget(PlacedLocation placedLocation)
    {
        foreach (PlacedLocationShape target in placedLocation.Targets)
            if (Reaches(placedLocation, target)) return target;
        return null;
    }

    /// <summary>The edge of the ground a location shapes (<see cref="RoadLocationProtection.ArrivalRadiusAt"/>) on the side of
    /// <paramref name="q"/> (due +z where <paramref name="q"/> is within 1 cm of the centre).</summary>
    private static Vector2 EdgeToward(Vector2 centre, float radius, Vector2 q)
    {
        Vector2 out1 = q - centre;
        out1 = out1.sqrMagnitude < 1e-4f ? new Vector2(0f, 1f) : out1.normalized;
        return centre + out1 * RoadLocationProtection.ArrivalRadiusAt(centre, radius);
    }

    /// <summary>
    /// The height the network arriving at the location at <paramref name="centre"/> (exterior <paramref name="radius"/>, as asked)
    /// from <paramref name="from"/> must end level with to reach it (<see cref="ReachRise"/>): the one owner of a location's arrival
    /// height (the location's ground at its edge). Placed before its roads, its landing's ground
    /// (<see cref="PlacedLocationShape.Landing"/> on its placed ground). Else its single levelled platform, never below its root
    /// (<see cref="LocationLevelling.ApproachHeight"/>), the flat it is entered on. Else (no flat, several levels, or no
    /// levelling known) its ground at its edge on that side: the edge of the ground it shapes
    /// (<see cref="RoadLocationProtection.ArrivalRadiusAt"/>) toward <paramref name="from"/>, as its levelling round its centre leaves
    /// it (<see cref="PlacedLocations.ExpectedGround"/>). A cabin only smooths the ground round it: with no level known, a
    /// road 10 m under AbandonedLogCabin04 reached it; its ground at its edge on the road's side (10 m out, 185.3 m) is still 4.7
    /// m over the road's end. Its root, the ground under its centre, is not the level of a location entered from its side on a
    /// hillside (a troll cave's mouth). Null outside a generation, or for a point with no radius.
    /// </summary>
    internal static float? ArrivalHeight(Vector2 centre, float radius, Vector2 from)
    {
        if (PlacedLocations.TryGetReady(centre, out PlacedLocation placedLocation)) return placedLocation.LandingHeight;
        // Placed only to aim at (PlacedLocations.PlaceMistlandsDestinations), with a landing: its road stops at its edge, level with it.
        if (PlacedLocations.TryGetAimedLanding(centre, out float aimed)) return aimed;
        var world = GenerationWorld;
        if (world == null || radius <= 0f) return null;
        float root = LocationLevelling.CentreHeight(centre, world);
        IReadOnlyList<LevelOp>? ops = LocationLevelling.OpsAt(centre);
        if (LocationLevelling.ApproachHeight(root, ops) is float platform) return platform;
        Vector2 edge = EdgeToward(centre, radius, from);
        return PlacedLocations.ExpectedGround(centre, root, ops, world)(edge.x, edge.y);
    }

    /// <summary><see cref="ArrivalHeight"/> for network anywhere round the location, its edge read once a 5 degree bearing (a
    /// reached test asks of every road point in reach); null where the height is not known. Pure while preparation is
    /// closed (<see cref="LocationLevelling.Sealed"/>: the locations placed, their levelling and roots fixed), so kept per location
    /// for the rest of that generation's islands (<see cref="m_levelFrom"/>), its bearings shared by every worker.</summary>
    private static Func<Vector2, float>? ArrivalLevelFrom(Vector2 centre, float radius)
    {
        if (!LocationLevelling.Sealed) return BuildArrivalLevelFrom(centre, radius);
        int seal = LocationLevelling.SealCount;
        if (m_levelFromSeal != seal)
            lock (m_levelFrom)
                if (m_levelFromSeal != seal) { m_levelFrom.Clear(); m_levelFromSeal = seal; }
        return m_levelFrom.GetOrAdd((LocationKey(centre), radius), _ => BuildArrivalLevelFrom(centre, radius));
    }

    /// <summary>The locations' arrival levels (<see cref="ArrivalLevelFrom"/>) while preparation stays closed, by identity (LocationKey)
    /// and radius as asked; emptied when it is next closed (<see cref="m_levelFromSeal"/>).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<((float, float), float), Func<Vector2, float>?> m_levelFrom = new();
    private static volatile int m_levelFromSeal = -1;

    private static Func<Vector2, float>? BuildArrivalLevelFrom(Vector2 centre, float radius)
    {
        if (ArrivalHeight(centre, radius, centre) is not float level) return null;
        if (PlacedLocations.TryGetReady(centre, out _) || PlacedLocations.TryGetAimedLanding(centre, out _)) return _ => level;
        var world = GenerationWorld!;
        if (LocationLevelling.ApproachHeight(LocationLevelling.CentreHeight(centre, world), LocationLevelling.OpsAt(centre)).HasValue)
            return _ => level;
        var byBearing = new System.Collections.Concurrent.ConcurrentDictionary<int, float>();
        return q =>
        {
            int bearing = Mathf.RoundToInt(Mathf.Atan2(q.y - centre.y, q.x - centre.x) * Mathf.Rad2Deg / 5f);
            return byBearing.GetOrAdd(bearing, b =>
            {
                float a = b * 5f * Mathf.Deg2Rad;
                return ArrivalHeight(centre, radius, centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)))!.Value;
            });
        };
    }

    /// <summary>Why a road's end at one of its locations does not end level with the location (<see cref="ReachRise"/> of
    /// <see cref="ArrivalHeight"/> on its side, the one test <see cref="Reached"/> makes) and no approach staircase was laid from it onto the
    /// location by a way onto its landing (a placed location's, <see cref="PlanEntry"/>), or null. The
    /// end is where walking ends: the last road point, or the staircase the road ends on. Over as well as under, in every
    /// biome: such a road would not reach its location, so it is refused and the planner tries its other candidates (or the
    /// location goes unserved), but at a location on its second attempt, without height (<see cref="HeightNeeded"/>,
    /// <see cref="ReachOffLevel"/>).</summary>
    internal static (string refusal, string why)? EndNotLevel(List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans, List<RoadStairSpan> stairs,
        Vector2 startCenter, float startRadius, Vector2 endCenter, float endRadius, bool startAtLocation,
        bool endAtLocation, RoadRules rules, bool tally = true)
    {
        (string, string)? At(bool atStart, Vector2 centre, float radius, bool atLocation)
        {
            if (!atLocation || radius <= 0f || plans.Count == 0) return null;
            float height;
            RoadStairSpan? last = stairs.Find(s => atStart ? s.FromIndex == 0 : s.ToIndex == path.Count - 1);
            if (last != null) height = atStart ? last.FromHeight : last.ToHeight;
            else
            {
                var piece = atStart ? plans[0] : plans[plans.Count - 1];
                if (piece.Heights.Count == 0) return null;
                height = atStart ? piece.Heights[0] : piece.Heights[piece.Heights.Count - 1];
            }
            Vector2 end = path[atStart ? 0 : path.Count - 1];
            // An unentered ring end, on the first attempt or the fallback, asks the reached test's own ring verdict.
            // Being within LandingReach is not a built entry; LocationEndRefusal exempts entries actually planned.
            if (!HeightNeeded(centre) || PlacedLocations.TryGetReady(centre, out PlacedLocation placedLocation) && RingEnterable(placedLocation, rules))
            {
                float? standOff = StandOffLevel(centre, radius, rules);
                if (OffLevelAt(centre, radius, standOff, end, height, rules)) return null;
                if (!RingLevel(centre, radius, end, height, rules))
                    return (RingLevelRefusal, FormattableString.Invariant($"ends at its ring off its landing level ({height:F1} m)"));
                return AtStandOff(centre, radius, standOff, end, height, rules)
                    ? (RidgeRefusal, FormattableString.Invariant($"ends behind ground over {RidgeRise(rules):F0} m above it and its location"))
                    : (NotLevelRefusal, FormattableString.Invariant($"ends {(standOff ?? height) - height:+0.0;-0.0} m off its location, not at its stand-off, {Vector2.Distance(end, centre):F1} m out"));
            }
            // A custom location with no flat nor landing standing above the end: at its stand-off, as the reached test.
            if (StandOffLevel(centre, radius, rules) is float own && height < own)
                return OffLevelAt(centre, radius, own, end, height, rules) ? null
                    : (NotLevelRefusal, FormattableString.Invariant($"ends {own - height:F1} m under its location, not at its stand-off, {Vector2.Distance(end, centre):F1} m out"));
            if (ArrivalHeight(centre, radius, end) is not float locationLevel) return null;
            float off = height - locationLevel;
            if (FloatBits.Abs(off) <= ReachRise)
            {
                // Level enough to reach it, but a stair or more off (no staircase outside the Mountains): counted, kept.
                if (tally && RoadsLog && FloatBits.Abs(off) > StairLayout.StairFitsFrom) System.Threading.Interlocked.Increment(ref m_closeEnds);
                return null;
            }
            return (NotLevelRefusal, FormattableString.Invariant($"ends {FloatBits.Abs(off):F1} m {(off > 0f ? "over" : "under")} its location, not level with it, and no approach staircase onto it"));
        }
        return At(true, startCenter, startRadius, startAtLocation) ?? At(false, endCenter, endRadius, endAtLocation);
    }

    /// <summary>How many road ends were carried on from a location's ring to its edge (<see cref="CarryOnToEdges"/>).</summary>
    private static int m_carriedToEdge;
    /// <summary>For tests and the summary: road ends carried on to their location's edge this generation.</summary>
    internal static int CarriedToEdgeCount => m_carriedToEdge;
    /// <summary>A road end nearer its location's edge than this is not carried on.</summary>
    private const float CarryOnMin = 0.5f;

    /// <summary>
    /// The last stretch of a road whose end arrives level with a location that has no flat nor landing (not placed first, no single
    /// levelled platform, <see cref="LocationLevelling.ApproachHeight"/>): from its end at the ring (<see cref="KeepOutEdge"/>)
    /// straight on to the location's edge on its side, where its arrival height was measured (<see cref="ArrivalHeight"/>,
    /// <see cref="RoadLocationProtection.ArrivalRadiusAt"/>), from the road's height to that height, as a crypt's road is carried on
    /// to its door. In game: AbandonedLogCabin04 (-1867, 7101), the road at the right height but its end stopping
    /// short of the cabin, the road's whole blend kept outside the ground the cabin shapes. Not on the fallback (an end off
    /// level, <see cref="HeightNeeded"/>), nor from an end on stairs or with an approach staircase; none where the stretch
    /// cannot be planned (<see cref="RoadSpatialGrid.PlanLocationEntry"/>) or stands in water by the one fill-over-water rule
    /// (RoadWater.BuiltDryOrFilled within the earthwork cap): the road keeps its end. Only
    /// into a location on the preload list (<see cref="RoadLocationProtection.Enterable"/>: placed first with no landing to go onto,
    /// <see cref="PlacedLocations.FlatlessPlaced"/>), whose ground is known: the road to any other stops at its edge.
    /// </summary>
    private static List<RoadSpatialGrid.PlannedPath> CarryOnToEdges(List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, bool startAtLocation, bool endAtLocation, RoadRules rules)
    {
        var carried = new List<RoadSpatialGrid.PlannedPath>();
        var world = GenerationWorld;
        if (world == null || path.Count < 2 || plans.Count == 0) return carried;
        void At(bool atStart, Vector2 centre, float radius, bool atLocation)
        {
            // Only into a location that may be entered (on the preload list): at any other the road stops at its edge.
            if (!atLocation || radius <= 0f || PlacedLocations.TryGetReady(centre, out _) || !RoadLocationProtection.Enterable(centre) || !HeightNeeded(centre)) return;
            if (RoadEnd(atStart, path, plans, stairs, crossings) is not var (end, height, onStairs) || onStairs != null) return;
            float root = LocationLevelling.CentreHeight(centre, world);
            IReadOnlyList<LevelOp>? ops = LocationLevelling.OpsAt(centre);
            if (LocationLevelling.ApproachHeight(root, ops).HasValue) return;
            // Its end stood off a custom location standing above it (StandOffLevel) stays there.
            if (StandOffLevel(centre, radius, rules) is float own && height < own) return;
            Vector2 out1 = end - centre;
            float arrival = RoadLocationProtection.ArrivalRadiusAt(centre, radius), from = out1.magnitude;
            if (from - arrival < CarryOnMin) return;
            if (ArrivalHeight(centre, radius, end) is not float locationLevel || FloatBits.Abs(height - locationLevel) > ReachRise) return;
            Vector2 edge = centre + out1 * (arrival / from);
            Func<float, float, float> expected = PlacedLocations.ExpectedGround(centre, root, ops, world);
            float Ground(Vector2 q) => expected(q.x, q.y);
            var line = new List<Vector2> { end, edge };
            RoadSpatialGrid.PlannedPath? plan = RoadGrade.Trial(() => RoadSpatialGrid.PlanLocationEntry(line, width, world, rules, height, locationLevel, Ground,
                new RoadLocationProtection.Targets(null, centre)));
            // In water by the one rule for fill over water (RoadWater.BuiltDryOrFilled, at its built heights, within the earthwork
            // cap): its fill is judged as the road's own, by the one list's ridge judge (RoadRefusal reads carried edges with its road).
            if (plan == null || plan.Points.Count < 2) return;
            for (int i = 0; i < plan.Points.Count; i++)
            {
                Vector2 p = plan.Points[i];
                if (!RoadWater.BuiltDryOrFilled(world, p, plan.Heights[i], expected(p.x, p.y), rules.EarthworkLimit)) return;
            }
            // Nor where it meets the road's end a step no one walks up: a road ending on its own wade or raised ford, carried on at
            // dry land's floor (the one seam verdict on a ford's end, FordSeamMeets, as the road's own pieces are judged).
            if (atStart ? !FordSeamMeets(plan.Reversed(), plans[0], out _) : !FordSeamMeets(plans[plans.Count - 1], plan, out _)) return;
            carried.Add(plan);
        }
        At(true, startCenter, startRadius, startAtLocation);
        At(false, endCenter, endRadius, endAtLocation);
        return carried;
    }

    /// <summary>The refusal a road whose end is not level with its location is counted under (<see cref="EndNotLevel"/>).</summary>
    internal const string NotLevelRefusal = "end not level with its location";
    /// <summary>The refusal a road on the fallback whose end is behind a ridge from its location is counted under
    /// (<see cref="EndNotLevel"/>, <see cref="BehindRidge"/>).</summary>
    internal const string RidgeRefusal = "end behind a ridge from its location";

    /// <summary>Read the crossing registry under the same gate used by commits.
    /// Another island may append while this road looks for shared banks.</summary>
    internal static void SnapToExistingCrossings(IEnumerable<RoadCrossing> crossings, RoadRules rules)
    {
        lock (m_recordGate)
        {
            // Only this island's crossings and untagged ones: another island's is not this island's network (CrossIslandReads).
            int me = CrossIslandReads.Me;
            RoadCrossing? passed = null;
            bool Seen(RoadCrossing existing) { if (CrossIslandReads.Sees(me, existing.Island)) return true; passed = existing; return false; }
            // A run of back-to-back crossings (a raised pool, a wade, a bridge: one river crossed in
            // pieces) that spans the same water as a crossing another road built is replaced by that
            // one crossing (measured: a 3-piece chain ran 6 m beside a 53 m bridge; piece by piece
            // no bank matched, end to end both did).
            if (rules.CorridorOn && crossings is List<RoadCrossing> list && list.Count > 1)
            {
                var crossingsList = list;
                crossingsList.Sort((x, y) => x.FromIndex.CompareTo(y.FromIndex));
                for (int a = 0; a < crossingsList.Count; a++)
                {
                    int b = a;
                    while (b + 1 < crossingsList.Count && Vector2.Distance(crossingsList[b].ToBank, crossingsList[b + 1].FromBank) < 1f) b++;
                    if (b == a) continue;
                    var span = RoadCrossing.Between(crossingsList[a].FromBank, crossingsList[b].ToBank, crossingsList[a].RiverbedHeight,
                        (crossingsList[a].FromBank + crossingsList[b].ToBank) * 0.5f, 0f, crossingsList[a].Kind, crossingsList[a].Style);
                    span.EndsToWater = crossingsList[a].EndsToWater;
                    RoadCrossing? match = null; float best = float.MaxValue;
                    foreach (RoadCrossing existing in m_roadCrossings)
                        if (SameCorridorCrossing(existing, span, rules, out float d) && d < best && Seen(existing)) { best = d; match = existing; }
                    if (match == null) { a = b; continue; }
                    var first = crossingsList[a];
                    int toIndex = crossingsList[b].ToIndex;
                    var toLand = crossingsList[b].ToLand;
                    first.SnapTo(match);
                    first.Shared = true;
                    first.ToIndex = toIndex;
                    first.ToLand = toLand;
                    crossingsList.RemoveRange(a + 1, b - a);
                    System.Threading.Interlocked.Increment(ref m_chainsShared);
                }
            }
            foreach (RoadCrossing crossing in crossings)
            {
                RoadCrossing? match = null;
                foreach (RoadCrossing existing in m_roadCrossings)
                    if (RoadCrossing.SameBanks(existing, crossing) && Seen(existing)) { match = existing; break; }
                // Two roads crossing the same water side by side share one crossing (the corridor
                // snap's rule for crossings; measured: two roads left one place through a pool,
                // each with its own ford 6.5 m apart). Nearest qualifying site wins.
                if (match == null && rules.CorridorOn)
                {
                    float best = float.MaxValue;
                    foreach (RoadCrossing existing in m_roadCrossings)
                        if (SameCorridorCrossing(existing, crossing, rules, out float d) && d < best && Seen(existing)) { best = d; match = existing; }
                }
                if (match != null)
                {
                    crossing.SnapTo(match);
                    crossing.Shared = true;
                }
            }
            if (passed != null) CrossIslandReads.Skipped(CrossIslandReads.Kind.Crossings, passed.Island, passed.Center);
        }
    }

    /// <summary>Whether <paramref name="c"/> is the crossing <paramref name="existing"/> stands at, by the rule
    /// <see cref="SnapToExistingCrossings"/> snaps a crossing to another by: the same banks (RoadCrossing.SameBanks), or, with the
    /// corridor snap on, the same water side by side (<see cref="SameCorridorCrossing"/>).</summary>
    internal static bool SameSite(RoadCrossing existing, RoadCrossing c, RoadRules rules) =>
        RoadCrossing.SameBanks(existing, c) || (rules.CorridorOn && SameCorridorCrossing(existing, c, rules, out _));

    /// <summary>Both banks within <see cref="CorridorSnap"/> of the other crossing's (either order),
    /// heading within <see cref="CorridorAngle"/>, bank ground within <see cref="CorridorHeight"/>: the ground before roads the
    /// banks were found on (<see cref="RoadCrossingDetector.Ground"/>).</summary>
    internal static bool SameCorridorCrossing(RoadCrossing existing, RoadCrossing c, RoadRules rules, out float distance)
    {
        distance = float.MaxValue;
        if (FloatBits.Abs(Vector2.Dot(existing.Direction, c.Direction)) < Mathf.Cos(CorridorAngle * Mathf.PI / 180f)) return false;
        bool same = (existing.FromBank - c.FromBank).sqrMagnitude <= (existing.FromBank - c.ToBank).sqrMagnitude;
        Vector2 ef = same ? existing.FromBank : existing.ToBank, et = same ? existing.ToBank : existing.FromBank;
        float df = Vector2.Distance(ef, c.FromBank), dt = Vector2.Distance(et, c.ToBank);
        if (df > rules.CorridorSnap || dt > rules.CorridorSnap) return false;
        var world = WorldGenerator.instance;
        if (world != null)
        {
            float H(Vector2 q) => RoadCrossingDetector.Ground(q.x, q.y, world);
            if (FloatBits.Abs(H(ef) - H(c.FromBank)) > CorridorHeight || FloatBits.Abs(H(et) - H(c.ToBank)) > CorridorHeight) return false;
        }
        distance = df + dt;
        return true;
    }

    private static int m_roadsGeneratedCount = 0;
    /// <summary>The last road number handed out (a road start's label where it has none): every road committed, an island's
    /// hidden while it builds too, so no two share one; as <see cref="m_roadsGeneratedCount"/> where nothing is hidden. Under
    /// <see cref="m_recordGate"/>.</summary>
    private static int s_roadNumbers;
    private static List<(Vector2 position, string label)> m_roadStartPoints = new();
    /// <summary>The island worker that recorded each of <see cref="m_roadStartPoints"/> (<see cref="CrossIslandReads.Tag"/>), for
    /// a failed island's roads to be left out by it (<see cref="ForgetNetworkOn"/>); none for a road loaded or made by hand. Under
    /// <see cref="m_recordGate"/>.</summary>
    private static readonly Dictionary<(Vector2 position, string label), int> m_startTags = new();
    /// <summary>The start points an island hidden while it builds (CrossIslandReads.Hide) recorded, by its tag, in the order it
    /// recorded them: kept out of <see cref="m_roadStartPoints"/> until its show (<see cref="FoldStagedStarts"/>), dropped when
    /// it is forgotten. Under <see cref="m_recordGate"/>.</summary>
    private static readonly Dictionary<int, List<(Vector2 position, string label)>> m_stagedStarts = new();
    private static readonly List<RoadCrossing> m_roadCrossings = new();
#if ROADS_TESTS
    /// <summary>The crossings list itself, for the tests that seed it as a generation would.</summary>
    internal static List<RoadCrossing> CrossingRegistry => m_roadCrossings;
#endif

    public static bool RoadsGenerated => m_roadsGenerated;
    /// <summary>
    /// Whether the world's locations are in place, so roads may be loaded or built.
    ///
    /// Not just "our event fired". Valheim 1.0 writes ZoneSystem's
    /// m_locationsGenerated straight from the save when a world is read from
    /// disk, bypassing the property setter that raises
    /// GenerateLocationsCompleted -- so on an existing world the event never
    /// arrives, no matter how early we subscribed. Before 1.0 the setter was the
    /// only writer and the event always came. Ask the game what is true rather
    /// than relying on having been told.
    /// </summary>
    public static bool IsLocationsReady =>
        m_locationsReady || (ZoneSystem.instance != null && ZoneSystem.instance.LocationsGenerated);

    /// <summary>River crossings of the generated roads (fords and bridges
    /// prototypes): empty unless the network was generated with either on.
    /// A copy taken under the gate islands add them under (<see cref="CrossingsSnapshot"/>): an island appending meanwhile
    /// does not change it, and an island hidden while it builds is not in it.</summary>
    public static IReadOnlyList<RoadCrossing> GetRoadCrossings() => CrossingsSnapshot();
    /// <summary><see cref="CrossingsSnapshot"/> as an array (the topology task's copy).</summary>
    internal static RoadCrossing[] CopyRoadCrossings() => CrossingsSnapshot().ToArray();
    /// <summary>The crossings and the road start points in a fixed order, whichever island committed its roads first
    /// (the same rule as <see cref="StairStructures.SortCanonical"/>): generation lays islands in parallel, and the saved
    /// bytes must not depend on which finished first. Crossings by their banks, start points by position then label. No
    /// reader takes a crossing by its index or reads a road's crossings as a run (they are matched by banks, walked as
    /// sites, or counted), so the order within a road is not kept.</summary>
    /// <summary>Canonical ordering of two crossings for saved records and distinct-site selection.</summary>
    internal static int CompareCrossingsCanonical(RoadCrossing a, RoadCrossing b)
    {
        int c = a.FromBank.x.CompareTo(b.FromBank.x);
        if (c == 0) c = a.FromBank.y.CompareTo(b.FromBank.y);
        if (c == 0) c = a.ToBank.x.CompareTo(b.ToBank.x);
        if (c == 0) c = a.ToBank.y.CompareTo(b.ToBank.y);
        if (c == 0) c = a.Kind.CompareTo(b.Kind);
        if (c == 0) c = a.Style.CompareTo(b.Style);
        if (c == 0) c = a.ValleyJump.CompareTo(b.ValleyJump);
        return c != 0 ? c : a.RiverbedHeight.CompareTo(b.RiverbedHeight);
    }

    internal static void SortRecordsCanonical()
    {
        lock (m_recordGate)
        {
            CrossIslandReads.SortShown(m_roadCrossings, c => c.Island, CompareCrossingsCanonical);
            m_roadStartPoints.Sort((a, b) =>
            {
                int c = a.position.x.CompareTo(b.position.x);
                if (c == 0) c = a.position.y.CompareTo(b.position.y);
                return c != 0 ? c : string.CompareOrdinal(a.label, b.label);
            });
        }
    }
    /// <summary>The crossings built so far, copied under the gate commits take (another island may append meanwhile): on an
    /// island worker, its own island's and untagged ones; off one, all but an island hidden while it builds (CrossIslandReads).
    /// The one read of the crossings outside their commits: the crossings themselves, not copies of them.</summary>
    internal static List<RoadCrossing> CrossingsSnapshot()
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        lock (m_recordGate) return Visible(m_roadCrossings, view);
    }

    /// <summary>A copy of <paramref name="all"/> holding what <paramref name="view"/> sees of it. The caller holds the gate.
    /// Not counted: the whole list is filtered, near or far; the reads near a location count.</summary>
    private static List<RoadCrossing> Visible(List<RoadCrossing> all, CrossIslandReads.View view)
    {
        if (view.SeesAll) return new List<RoadCrossing>(all);
        var visible = new List<RoadCrossing>(all.Count);
        foreach (RoadCrossing c in all)
            if (view.Sees(c.Island)) visible.Add(c);
        return visible;
    }
    public static bool RoadsLoadedFromZDO => m_roadsLoadedFromZDO;
    /// <summary>Whether the network must be saved in full (<see cref="m_networkDirty"/>).</summary>
    public static bool NetworkDirty => m_networkDirty;
    public static bool RoadsAvailable => !RoadLifecycleManager.WorkersOwnWorld && NetworkInMemory;
    /// <summary>Whether a network is in memory (generated, loaded, or added to), whoever may use it now: a generation that
    /// replaces it asks this, as <see cref="RoadsAvailable"/> is false while the generation's workers own the world.</summary>
    internal static bool NetworkInMemory => m_roadsGenerated || m_roadsLoadedFromZDO || m_networkDirty || m_networkReceived;

    /// <summary>Whether the network in memory is one the server sent this client (RoadNetworkSync).</summary>
    internal static bool NetworkReceived => m_networkReceived;

    /// <summary>
    /// Whether a world without persisted roads generates its network when the
    /// player spawns. Off (PROCEDURALROADS_GENERATE_ROADS_ON_LOAD=0), the world
    /// stays road-free until road_generate or road_regen_islands asks; a
    /// validation loop on one location then pays seconds, not a whole-world
    /// generation. There is no config key for this: it is a switch for
    /// developing the mod, and a config key cannot be taken back once written.
    /// </summary>
    public static bool GenerateOnLoad = true;

    /// <summary>
    /// Between choosing the destinations and building the roads: the preparation steps that location the locations their
    /// landing waits for (<see cref="LocationsFirstLoad"/>), each step a stage with its own progress on the loading panel.
    /// Every generation runs them (<see cref="PrepareSteps"/>): the locations a generation will visit are the locations it
    /// places first. Placing waits for the game's frames, so every generation is the owned one, run over frames
    /// (<see cref="RoadLifecycleManager.Tick"/>); only the offline tools drain a preparation in one call, with a hook of
    /// their own that needs no frames. Settable for tests.
    /// </summary>
    internal static Func<GenerationWork, RoadPreparation, IEnumerable<bool>>? LocationsFirst;

    internal static void ApplyGeneratedNetworkToLoadedZones(RoadRules rules)
    {
        // Zones generated during the loading screen (around the login position)
        // exist before the network does; give them their roads now.
        int zones = RoadTerrainModifier.ApplyToLoadedZones();
        Log.LogDebug($"Queued road terrain for {zones} zone(s) loaded before generation");
        int bridgeZones = StructurePlacement.SpawnInLoadedZones(rules);
        if (bridgeZones > 0)
            Log.LogDebug($"Spawned bridges into {bridgeZones} zone(s) loaded before generation");
    }

    /// <summary>A staged island published while the game is played reaches the zones loaded now: each gets the terrain it does not
    /// carry yet and no other (RoadTerrainModifier.ApplyAdditionsToLoadedZones), so what players dug or built up in the roads
    /// already there stays; then the pieces it is owed.</summary>
    private static void ApplyIslandToLoadedZones(RoadRules rules)
    {
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        StructurePlacement.SpawnInLoadedZones(rules);
    }

    /// <summary>
    /// Get the start points of all generated roads for visualization.
    /// </summary>
    public static IReadOnlyList<(Vector2 position, string label)> GetRoadStartPoints()
    {
        lock (m_recordGate) return new List<(Vector2 position, string label)>(m_roadStartPoints);
    }

    /// <summary>A road's start, recorded on this thread's island (<see cref="CrossIslandReads.Tag"/>): one an island hidden while it
    /// builds records waits for its show (<see cref="m_stagedStarts"/>).</summary>
    internal static void RecordStart(Vector2 at, string label)
    {
        int tag = CrossIslandReads.Tag;
        lock (m_recordGate)
        {
            if (CrossIslandReads.IsHidden(tag))
            {
                if (!m_stagedStarts.TryGetValue(tag, out var staged)) m_stagedStarts[tag] = staged = new List<(Vector2 position, string label)>();
                staged.Add((at, label));
            }
            else { m_roadStartPoints.Add((at, label)); m_startTags[(at, label)] = tag; }
        }
    }

    /// <summary>Island <paramref name="tag"/>'s staged start points join the network's, in the order it recorded them: its
    /// show, on the main thread, before CrossIslandReads.Show.</summary>
    internal static void FoldStagedStarts(int tag)
    {
        lock (m_recordGate)
        {
            if (!m_stagedStarts.TryGetValue(tag, out var staged)) return;
            m_stagedStarts.Remove(tag);
            foreach (var s in staged) { m_roadStartPoints.Add(s); m_startTags[s] = tag; }
        }
    }

    public static void Initialize() => Reset();

    /// <summary>
    /// Called when location generation is complete. Does not trigger road generation.
    /// </summary>
    public static void MarkLocationsReady()
    {
        m_locationsReady = true;
        Log.LogDebug("Locations marked ready for road generation");
    }

    /// <summary>
    /// Called when roads have been loaded from ZDO persistence (existing world).
    /// </summary>
    public static void MarkRoadsLoadedFromZDO()
    {
        m_roadsLoadedFromZDO = true;
        Log.LogDebug("Roads marked as loaded from ZDO persistence");
    }

#if ROADS_TESTS
    /// <summary>
    /// Tests: a whole-world generation run to its end as the game runs it (<see cref="RoadLifecycleManager.Begin"/>, its
    /// frames pumped): with <paramref name="force"/> as road_generate runs it (<see cref="RoadLifecycleManager.BeginForOperator"/>),
    /// without as the load does (a fresh world's first load, as a dedicated server loads it: staged when <paramref name="rules"/> say so, no Play now). Throws as the game's
    /// console would say it: busy, or the generation failed.
    /// </summary>
    internal static void GenerateRoads(RoadRules rules, bool force = false)
    {
        if (RoadLifecycleManager.HasNetwork && !force) return;
        string? refused = force
            ? RoadLifecycleManager.BeginForOperator(rules, null, line => Log.LogInfo(line))
            : RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: false)) ? null : RoadLifecycleManager.Busy;
        if (refused == RoadLifecycleManager.Busy) throw new InvalidOperationException(refused);
        RoadLifecycleManager.RunToEndForTests();
        // A staged first load: the islands it left for later built and published as the game's frames would, nobody playing.
        while (StagedIslands.Holds)
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            System.Threading.Thread.Yield();
        }
    }

    /// <summary>Tests: road_regen_islands at <paramref name="worldPos"/>, run to its end as the game runs it. Returns whether it
    /// was regenerated, and its summary or why not.</summary>
    internal static bool RegenerateIslandAt(RoadRules rules, Vector3 worldPos, out string summary)
    {
        GenerationWork? done = null;
        var told = new List<string>();
        string? refused = RoadLifecycleManager.BeginForOperator(rules, worldPos, told.Add, work => done = work);
        if (refused == RoadLifecycleManager.Busy) throw new InvalidOperationException(refused);
        if (refused == null) RoadLifecycleManager.RunToEndForTests();
        summary = done?.Summary ?? refused ?? (told.Count > 0 ? told[told.Count - 1] : "Nothing was regenerated");
        return done != null;
    }
#endif

    /// <summary>
    /// A generation's main-thread preparation, as steps the owned generation runs over frames: the destinations chosen,
    /// the locations among them that wait for their placing placed first (<see cref="LocationsFirst"/>) and made ready, then
    /// everything the island workers read. The one way a network is prepared, for the whole world or (with
    /// <paramref name="islands"/>) for a set of islands, which either replace the network or are built again in it, the rest
    /// of it kept (<see cref="IslandSet.KeepTheRest"/>). <paramref name="staged"/>: a world's first network staged
    /// (StagedIslands.Stages): the whole world is prepared and chosen as ever, and the chosen islands off the starting area are
    /// left unbuilt (<see cref="GenerationWork.Later"/>).
    /// </summary>
    internal static RoadPreparation BeginPreparation(bool force, RoadRules rules, NetworkCutoff.Next cutoff, IslandSet? islands = null,
        bool staged = false)
    {
        var world=WorldGenerator.instance;
        var zones=ZoneSystem.instance;
        var start=DateTime.Now;
        return new RoadPreparation(p=>PrepareSteps(force,islands,world,zones,rules,cutoff,start,p,staged));
    }

    /// <summary>
    /// A staged queue's run prepared again on the network a save loaded (StagedIslands.Resume), as steps the queue's
    /// frame runs (no world hold: play and joins go on). Not <see cref="PrepareSteps"/>: the whole-world selection is not made
    /// again (<paramref name="record"/> carries its result: each waiting island's number, destinations, pool and pitch share,
    /// the run's settings), and nothing of the loaded network starts afresh (<see cref="UseRunSearches"/> alone, never
    /// <see cref="ResetGenerationState"/>). The islands are found again by the detector (centre and cell count); one not found
    /// refuses the resume (a record saved for another network is not resumed at all, StagedIslands.Resume: an island built since,
    /// by road_regen_islands, moved the network's version). The rest is the first load's
    /// preparation for the waiting islands' destinations only: their placings predicted or read (<see cref="LocationsFirst"/>),
    /// their ground, their not-placed verdicts, the seal, their doors. The loaded network is kept apart from them
    /// (<see cref="KeepLoadedNetworkApart"/>). Its result's <see cref="GenerationWork.Islands"/> hold every place of the chosen
    /// list (a published place holds no island and no destination), so each island keeps its number.
    /// </summary>
    internal static RoadPreparation BeginStagedResume(StagedQueueRecord record)
    {
        var world = WorldGenerator.instance;
        var start = DateTime.Now;
        return new RoadPreparation(p => StagedResumeSteps(record, world, start, p));
    }

    private static IEnumerable<bool> StagedResumeSteps(StagedQueueRecord record, WorldGenerator? world, DateTime startTime, RoadPreparation preparation)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) { preparation.Refuse(RoadLifecycleManager.NotTheServer); yield break; }
        if (world == null) { preparation.Refuse("WorldGenerator not available, cannot resume staged generation"); yield break; }
        RoadRules rules = record.Rules;
        preparation.WhilePlaying = true;
        preparation.BeginStage("Finding the staged islands again"); yield return true;
        List<Island>? islands = null;
        foreach (var step in ManualRoads.IslandsForRoads(world, rules, preparation, value => islands = value)) yield return step;
        // A record cannot have chosen more islands than the world has (its bytes are refused before anything is sized by them).
        if (record.ChosenCount > islands!.Count)
        {
            preparation.Refuse($"Staged generation not resumed: the saved queue chose {record.ChosenCount} island(s), and this world has {islands.Count}");
            yield break;
        }
        var found = new Dictionary<int, Island>();
        foreach (StagedQueueRecord.Waiting waiting in record.Islands)
        {
            Island? island = islands!.FirstOrDefault(i => i.CellCount == waiting.Cells && (i.Center - waiting.Centre).sqrMagnitude < 1f);
            if (island == null)
            {
                preparation.Refuse(System.FormattableString.Invariant(
                    $"Staged generation not resumed: island {waiting.Number} (centre {waiting.Centre.x:F0}, {waiting.Centre.y:F0}, {waiting.Cells} cells) is not among this world's islands"));
                yield break;
            }
            found[waiting.Number] = island;
        }
        preparation.BeginStage("Indexing island membership", found.Sum(f => (long)f.Value.Cells.Count), "cells"); yield return true;
        foreach (var kv in found)
            foreach (var step in kv.Value.PrepareMembership(preparation)) yield return step;

        var work = new GenerationWork(startTime, world, rules, wholeWorld: true) { SavedPitchShares = new float[record.ChosenCount] };
        var waitingBy = record.Islands.ToDictionary(w => w.Number);
        for (int place = 0; place < record.ChosenCount; place++)
        {
            if (waitingBy.TryGetValue(place + 1, out StagedQueueRecord.Waiting? waiting))
            {
                work.Islands.Add(new IslandWork(found[place + 1], waiting.Destinations, null, 0f, waiting.Candidates));
                work.SavedPitchShares[place] = waiting.PitchShare;
                work.Later.Add(place);
            }
            else work.Islands.Add(new IslandWork(new Island(), new List<(string name, Vector3 position, float radius)>(), null, 0f));
        }
        // The islands that failed before the save stay failed (StagedIslands.Failed: never tried again, counted by road_staged,
        // kept by the next save's record; StagedQueueRecord.Read keeps each number among the chosen, once).
        foreach (int number in record.Failed)
            work.FailedIslands.Enqueue((number, work.Islands[number - 1].Island, new InvalidOperationException("it failed before the save")));
        Log.LogInfo($"Staged generation resumes: {work.Later.Count} of the {record.ChosenCount} chosen island(s) wait: " +
            (work.Later.Count == 0 ? "none" : string.Join(", ", work.Later.OrderBy(i => i).Select(i => $"number {i + 1} (id {work.Islands[i].Island.Id})"))));
        if (work.Later.Count == 0) { preparation.Result = work; yield break; }
        // Each waiting island weighed for the queue's order (GenerationWork.Slowness), one island a step.
        preparation.BeginStage("Weighing the islands left", work.Later.Count, "islands"); yield return true;
        foreach (int place in work.Later.OrderBy(i => i)) { work.Slowness(place); yield return true; }

        UseRunSearches(world, rules);
        KeepLoadedNetworkApart();
        yield return true;
        if (LocationsFirst != null)
            foreach (var step in RoadPreparation.Own(LocationsFirst(work, preparation))) yield return step;
        IEnumerable<(string name, Vector3 position, float radius)> destinations =
            work.AllSelected.Concat(work.Islands.SelectMany(i => i.Candidates));
        foreach (var step in PlacedLocations.PrepareSteps(LevellingGround(world), preparation, world,
            rules, destinations.Select(d => new Vector2(d.position.x, d.position.z)), whilePlaying: true)) yield return step;
        PlacedLocations.FindNotPlaced(work.AllSelected.Select(d => new Vector2(d.position.x, d.position.z)), world,
            work.Islands.SelectMany(i => i.Candidates).Select(d => new Vector2(d.position.x, d.position.z)));
        foreach (var step in PrepareAndSealSteps(preparation, seal: false)) yield return step;
        foreach (var step in CatalogueDoors(work, preparation, rules)) yield return step;
        preparation.Result = work;
    }

    /// <summary>
    /// The islands a generation builds ("regenerate a set of islands keeping the rest"): the one at a point (road_regen_islands
    /// x z), or those <see cref="Pick"/> takes from the islands the current detector finds (road_regen_islands with no island
    /// named: the ones IslandRegenPlan.Classify does not keep). With <see cref="KeepTheRest"/> the network off them stays as it
    /// is (<see cref="KeepNetworkOff"/>); without (the developer's replace-all form), they replace the whole network.
    /// </summary>
    internal sealed class IslandSet
    {
        internal readonly Vector3? At;
        internal readonly Func<IReadOnlyList<Island>, List<Island>>? Pick;
        internal readonly bool KeepTheRest;
        private IslandSet(Vector3? at, Func<IReadOnlyList<Island>, List<Island>>? pick, bool keepTheRest) { At = at; Pick = pick; KeepTheRest = keepTheRest; }
        /// <summary>The island at <paramref name="at"/>.</summary>
        internal static IslandSet There(Vector3 at, bool keepTheRest) => new(at, null, keepTheRest);
        /// <summary>The islands <paramref name="pick"/> takes from the detector's, the rest of the network kept.</summary>
        internal static IslandSet Picked(Func<IReadOnlyList<Island>, List<Island>> pick) => new(null, pick, keepTheRest: true);

        /// <summary>Why <paramref name="island"/> is not built again in a kept network, or null: IslandRegenPlan.Classify keeps it
        /// (an explored zone, a manual road), read from the network in memory before anything is cleared. The one check of
        /// road_regen_islands' refusal, as the run is asked for (RoadLifecycleManager.RegenerateIslands, BeginForOperator) and as
        /// it is prepared.</summary>
        internal static string? NotBuiltAgain(Island island) =>
            IslandRegenPlan.Classify(new[] { island }, NetworkCutoff.Explored, RoadSpatialGrid.ReadLaidRoads())[0].WhyKept is string kept
                ? $"Not built again: {kept}. An explored island is never built again; only an island with no explored zone and no manual road is" : null;

        /// <summary>Of <paramref name="picked"/>, the islands built again: those the whole-world selection chooses
        /// (<paramref name="selected"/>, RoadNetworkSelection.Islands). A picked island it does not choose keeps its roads (kept by
        /// the selection): a regeneration never leaves an island with fewer roads and none in their place. <paramref name="kept"/>
        /// names them for the log, or null.</summary>
        internal static List<Island> Chosen(IReadOnlyList<Island> picked, IReadOnlyCollection<Island> selected, out string? kept)
        {
            var chosen = picked.Where(selected.Contains).ToList();
            var left = picked.Where(i => !selected.Contains(i)).Select(i => i.Id).ToList();
            kept = left.Count == 0 ? null
                : $"{left.Count} island(s) not chosen by the generation keep their roads as they are (kept by the selection): {string.Join(", ", left)}";
            return chosen;
        }

        /// <summary>The islands it builds, from <paramref name="found"/> (the detector's), or why none.</summary>
        internal List<Island> From(IReadOnlyList<Island> found, out string? none)
        {
            none = null;
            if (At is Vector3 at)
            {
                Island? there = found.FirstOrDefault(i => i.ContainsPoint(at));
                if (there == null) { none = $"No island at ({at.x:F0},{at.z:F0})"; return new List<Island>(); }
                if (KeepTheRest && NotBuiltAgain(there) is string kept) { none = kept; return new List<Island>(); }
                return new List<Island> { there };
            }
            List<Island> picked = Pick!(found);
            if (picked.Count == 0) none = "No island to build again";
            return picked;
        }
    }

    private static IEnumerable<bool> PrepareSteps(bool force,IslandSet? only,WorldGenerator? capturedWorld,ZoneSystem? capturedZones,
        RoadRules rules,NetworkCutoff.Next cutoff,DateTime startTime,RoadPreparation preparation,bool staged)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork)
        {
            preparation.Refuse(RoadLifecycleManager.NotTheServer);
            yield break;
        }
        if (NetworkInMemory && !force) yield break;
        // The network an island set keeps the rest of: the one in memory as the run starts, which an operator's run has
        // written into the world (RoadLifecycleManager.BeginForOperator) and which is read back from there (KeepNetworkOff).
        bool keepTheRest = only?.KeepTheRest == true && NetworkInMemory;
        // The whole world starts afresh here; one island only once its island is found and has locations to go to
        // (a point in the ocean leaves the network as it is).
        if (only == null && force && NetworkInMemory) ResetData();
        if (capturedWorld == null || capturedZones == null)
        {
            preparation.Refuse(capturedWorld == null ? "WorldGenerator not available, cannot generate roads" : "ZoneSystem not available, cannot generate roads");
            yield break;
        }

        preparation.BeginStage("Preparing road settings"); yield return true;
        Log.LogDebug("Starting road network generation...");
        // The effective settings, once per generation (the .cfg's among them), and the ambient record an owner with no record
        // to hand reads (RoadRules.Ambient).
        RoadRules ambient = RoadRules.Ambient;
        Log.LogDebug($"Road rules: {rules}; ambient {(ambient == rules ? "the same" : ambient.ToString())}");

        var world = capturedWorld;
        // The zones the network leaves alone, captured once for the whole world and for one island alike: before a
        // destination is chosen (a protected one is not) and before any is placed (a zone its placing generates is the
        // network's). Put back with the old network if none is published (RoadLifecycleManager.BeginForOperator).
        NetworkCutoff.BeginNewNetwork(cutoff);
        // Eligibility and destination selection read GenerationRules before an island replaces the old network.
        // ResetGenerationState installs the same record after that replacement.
        m_generationRules = rules;
        if (only == null) ResetGenerationState(world, rules);

        LocationData? locations=null;
        foreach(var step in GatherLocationSteps(capturedZones,rules,preparation,value=>locations=value)) yield return step;
        if(locations==null) { preparation.Refuse("No location data available"); yield break; }

        List<Island>? islands=null;
        foreach(var step in ManualRoads.IslandsForRoads(world,rules,preparation,value=>islands=value)) yield return step;
        // Every island is indexed and its eligible destinations found as for the whole world: the world's selection is the
        // land the destination budget is shared over (RoadNetworkSelection.Shared), so an island built on its own gets the
        // same quota as in a whole-world generation.
        List<Island>? rebuilt = null;
        if (only != null)
        {
            rebuilt = only.From(islands!, out string? none);
            if (none != null) { preparation.Refuse(none); yield break; }
        }
        preparation.BeginStage("Indexing island membership",islands!.Sum(i=>(long)i.Cells.Count),"cells"); yield return true;
        foreach(var island in islands!)
            foreach(var step in island.PrepareMembership(preparation)) yield return step;

        preparation.BeginStage("Finding island destinations",(long)islands.Count*locations.Value.AllLocations.Count,"location checks"); yield return true;
        var eligible=new Dictionary<Island,List<(string name,Vector3 position,float radius)>>();
        // An island with a destination: its land by biome (RoadBiome.LandOf), which the equal spread of the island draw balances.
        var biomeLand=new Dictionary<Island,Dictionary<Heightmap.Biome,double>>();
        foreach(var island in islands)
        {
            var found=new List<(string name,Vector3 position,float radius)>();
            foreach(var loc in locations.Value.AllLocations)
            {
                if(IsIslandDestination(island,loc,world,rules)) found.Add(loc);
                if(preparation.Checkpoint()) yield return true;
            }
            eligible[island]=found;
            biomeLand[island]=found.Count>0 ? RoadBiome.LandOf(world,island) : new Dictionary<Heightmap.Biome,double>();
        }
        double LandIn(Island island, Heightmap.Biome biome) => biomeLand[island].TryGetValue(biome, out double land) ? land : 0;
        var spreadOver = RoadNetworkSelection.SpreadBiomes(rules);
        Vector3 spawn = locations.Value.SpawnPoint;
        Island? starterIsland = islands.FirstOrDefault(i => i.ContainsPoint(spawn));
        var worldSelection = RoadNetworkSelection.Islands(islands, i => eligible[i].Count, rules.IslandRoadPercentage,
            world.GetSeed(), i => eligible[i].Exists(l => rules.RequiredLocations.Contains(l.name)), starterIsland,
            rules.IslandSelection, LandIn, spreadOver);
        List<Island> selectedIslands;
        if (only != null && only.Pick == null)
        {
            if (eligible[rebuilt![0]].Count == 0) { preparation.Refuse($"Island {rebuilt[0].Id} has no road-eligible locations"); yield break; }
            selectedIslands = rebuilt;
        }
        else
        {
            selectedIslands = worldSelection;
            // A picked set: only the islands among them a whole-world generation chooses are built again, as it builds them;
            // the rest keep their roads (IslandSet.Chosen).
            if (rebuilt != null)
            {
                rebuilt = IslandSet.Chosen(rebuilt, selectedIslands, out string? keptBySelection);
                if (keptBySelection != null) Log.LogInfo(keptBySelection);
                if (rebuilt.Count == 0) { preparation.Refuse("No island to build again: the generation chooses none of them"); yield break; }
                selectedIslands = rebuilt;
            }
            Log.LogDebug($"Islands: {islands.Count} total, {selectedIslands.Count} selected (target {rules.IslandRoadPercentage}%, {rules.IslandSelection} with starter island; boss islands are not automatically included)");
            string Biomes(IEnumerable<Island> some) => string.Join(" ", spreadOver.Select(b => $"{b} {some.Sum(i => LandIn(i, b))/1_000_000:F2}"));
            foreach (var island in islands)
                Log.LogDebug($"Island pick: island {island.Id} area {island.ApproxArea/1_000_000:F2}km² candidates {eligible[island].Count} {(selectedIslands.Contains(island) ? "selected" : "left")}{(island == starterIsland ? " (starter)" : "")} biomes km² {Biomes(new[] { island })}");
            double chosenLand = spreadOver.Sum(b => selectedIslands.Sum(i => LandIn(i, b)));
            Log.LogDebug($"Island biomes: selected land km² {Biomes(selectedIslands)} (shares {string.Join(" ", spreadOver.Select(b => $"{b} {(chosenLand > 0 ? selectedIslands.Sum(i => LandIn(i, b)) / chosenLand : 0):P0}"))})");
        }

        preparation.BeginStage("Selecting road destinations",selectedIslands.Count,"islands"); yield return true;
        var work = new GenerationWork(startTime, world, rules, oneIsland: only != null && only.Pick == null, wholeWorld: only == null);
        var shared = RoadNetworkSelection.Shared(worldSelection, selectedIslands);
        long minimum = RoadNetworkSelection.MinimumQuotaTotal(shared.islands);
        if (minimum > rules.WorldDestinationBudget)
            Log.LogInfo($"The minimum quotas for {shared.islands} islands total {minimum}, above WorldDestinationBudget {rules.WorldDestinationBudget}. " +
                "Lower IslandRoadPercentage to select fewer islands. Required locations can add islands.");
        Log.LogDebug($"Destination budget: {rules.WorldDestinationBudget} shared over {shared.islands} islands, {worldSelection.Union(selectedIslands).Sum(i => (double)i.ApproxArea)/1_000_000:F1}km² of selected land (floor {RoadNetworkSelection.MinimumDestinationsPerIsland}, area power {RoadNetworkSelection.AreaWeightExponent})");
        foreach (var island in selectedIslands)
        {
            var candidates = eligible[island];
            if(candidates.Count==0) { preparation.Checkpoint(); yield return true; continue; }
            int maxLocs = RoadNetworkSelection.Quota(island.ApproxArea,shared.weight,shared.islands,rules.WorldDestinationBudget);
            var selected = SelectIslandDestinations(island, candidates, maxLocs, rules);
            Log.LogDebug($"Island {island.Id}: {candidates.Count} candidates -> {selected.Count} selected (quota {maxLocs}, area {island.ApproxArea/1_000_000:F1}km²)");
            // The spawn starts the island's roads only where the network may go (NetworkCutoff.Avoids); else its edge does.
            work.Islands.Add(new IslandWork(island, selected,
                island.ContainsPoint(spawn) && !NetworkCutoff.Avoids(spawn) ? spawn : (Vector3?)null,
                locations.Value.SpawnRadius, candidates));
            preparation.Checkpoint(); yield return true;
        }
        // A staged first network (StagedIslands): the chosen islands off the starting area wait, each keeping its place in the
        // chosen order; everything above and below is prepared for every chosen island, as with every island built first.
        if (staged && only == null)
        {
            work.Later = StagedIslands.Later(work.Islands.Select(i => i.Island).ToList(), spawn, rules.StagedFirstLoadRadius);
            Log.LogInfo($"Staged generation: {work.Building} of the {work.Islands.Count} chosen island(s) are built before play (the starter " +
                $"island and those within {rules.StagedFirstLoadRadius:F0} m of its land, or of the spawn where it gets no roads); {work.Later.Count} are built in the background, beside them on the workers they leave free and after: " +
                (work.Later.Count == 0 ? "none" : string.Join(", ", work.Later.OrderBy(i => i).Select(i => $"number {i + 1} (id {work.Islands[i].Island.Id})"))));
        }
        if (only != null)
        {
            // The islands start afresh from here as a whole-world generation does from its start; the network off them is
            // either gone or kept as it was (KeepNetworkOff).
            bool locationsWereReady = m_locationsReady;
            ResetData();
            m_locationsReady = locationsWereReady;
            ResetGenerationState(world, rules);
            if (keepTheRest)
            {
                foreach (var step in KeepNetworkOff(rebuilt!, rules, preparation)) yield return step;
                if (preparation.Refusal != null) yield break;
            }
        }
        // The locations whose landings wait for their placing are placed now, before their roads; then their ground is
        // rebuilt and their landings found, before the islands share them. Both before "Reading saved location
        // placements": it indexes the placements, these among them.
        if (LocationsFirst != null)
            foreach (var step in RoadPreparation.Own(LocationsFirst(work, preparation))) yield return step;
        // Every destination a road may go to, and the replacements' pool: one whose landing its levelling alone settles is
        // made ready from its predicted ground, not placed (PlacedLocations.Predicted).
        IEnumerable<(string name, Vector3 position, float radius)> destinations =
            work.AllSelected.Concat(work.Islands.SelectMany(i => i.Candidates));
        foreach (var step in PlacedLocations.PrepareSteps(LevellingGround(world), preparation, world,
            rules, destinations.Select(d => new Vector2(d.position.x, d.position.z)))) yield return step;
        if (RoadsLog && PlacedLocations.ReadyCount > 0) Log.LogDebug($"  {PlacedLocations.ReadyCount} location(s) placed before the roads, their roads to go onto their landings");
        // Which of the destinations get no road, their landing not known (PlacedLocations.NotPlaced): once, here on the
        // main thread, for the island workers to read.
        // The same verdict for every location a replacement may be drawn from (PlacedLocations.NoRoadAsReplacement).
        PlacedLocations.FindNotPlaced(work.AllSelected.Select(d => new Vector2(d.position.x, d.position.z)), world,
            work.Islands.SelectMany(i => i.Candidates).Select(d => new Vector2(d.position.x, d.position.z)));
        RoadParallel.IslandsRunning = Math.Min(work.Building, work.Workers);
        foreach(var step in PrepareAndSealSteps(preparation)) yield return step;
        foreach(var step in CatalogueDoors(work, preparation, rules)) yield return step;
        preparation.Result=work;
    }

    internal sealed class IslandWork
    {
        internal readonly Island Island;
        internal readonly List<(string name, Vector3 position, float radius)> Locations;
        internal readonly Vector3? Spawn;
        internal readonly float Radius;
        /// <summary>The island's eligible destinations the selection drew from (<see cref="IsIslandDestination"/>): the
        /// replacements' pool (<see cref="ReplaceUnreachedRounds"/>).</summary>
        internal readonly List<(string name, Vector3 position, float radius)> Candidates;
        internal IslandWork(Island island, List<(string name, Vector3 position, float radius)> locations, Vector3? spawn, float radius,
            List<(string name, Vector3 position, float radius)>? candidates = null)
        { Island = island; Locations = locations; Spawn = spawn; Radius = radius; Candidates = candidates ?? new(); }
    }

    internal sealed class GenerationWork
    {
        internal readonly DateTime StartTime;
        /// <summary>One island's regeneration (road_regen_islands): it says how it went in <see cref="Summary"/>.</summary>
        internal readonly bool OneIsland;
        /// <summary>One island's regeneration, as it went: set once the network is complete.</summary>
        internal string? Summary;
        /// <summary>The world the islands are built in.</summary>
        internal readonly WorldGenerator World;
        /// <summary>The settings this generation runs with, built once at its start and passed down (DESIGN-ROADSETTINGS).</summary>
        internal readonly RoadRules Rules;
        /// <summary>The whole world's generation (the load's, road_generate): an island that fails is left out and the others
        /// publish (<see cref="LeaveOutFailedIslands"/>). An island set's (road_regen_islands) fails whole, its old roads kept.</summary>
        internal readonly bool WholeWorld;
        internal GenerationWork(DateTime startTime, WorldGenerator world, RoadRules rules, bool oneIsland = false, bool wholeWorld = false)
        { StartTime = startTime; World = world; Rules = rules; OneIsland = oneIsland; WholeWorld = wholeWorld; }
        /// <summary>The islands of a whole-world generation that failed (a fault outside a road's own handler), by their number in
        /// the chosen order (1-based, CrossIslandReads): left out of the network (<see cref="LeaveOutFailedIslands"/>).</summary>
        internal readonly System.Collections.Concurrent.ConcurrentQueue<(int number, Island island, Exception error)> FailedIslands = new();
        /// <summary>What was said of the failed islands as the generation completed (<see cref="LeaveOutFailedIslands"/>), or null.</summary>
        internal string? FailedText;
        /// <summary>This generation's network replaced the one in memory (set as <see cref="CompleteGeneration"/> publishes it):
        /// a failure after this keeps it; one before discards it.</summary>
        internal bool Published;
        internal readonly List<IslandWork> Islands = new();
        /// <summary>The places in <see cref="Islands"/> of the chosen islands this run leaves unbuilt, for staged generation to
        /// build later (StagedIslands.Later, a staged first load: StagedIslands.Stages); empty otherwise. They stay in
        /// <see cref="Islands"/>, so every island keeps its number and pitch share (<see cref="Plan"/>).</summary>
        internal HashSet<int> Later = new();
        /// <summary>How many islands this run builds: the chosen ones but <see cref="Later"/>.</summary>
        internal int Building => Islands.Count - Later.Count;
        /// <summary>The memory admission the run's islands start through (<see cref="Run"/>), set once the islands left for later
        /// are weighed and before the first of the run's starts; null before. A staged queue reads it to start islands left for
        /// later beside the run's only once all of these are let start (StagedIslands.MayStartAnother).</summary>
        internal volatile GenerationMemory.IslandAdmission? RunAdmission;

        /// <summary>How many of the run's islands its admission has not let start yet (<see cref="RunAdmission"/>); null before it
        /// opens.</summary>
        internal int? RunIslandsToStart => RunAdmission is GenerationMemory.IslandAdmission admission ? Math.Max(0, m_runIslands - admission.Started) : null;

        private volatile int m_runIslands;
        internal readonly int Workers = RoadParallel.IslandWorkers;
        /// <summary>Each island as it ends, said in the log and counted in the progress: whether it failed (<see cref="FailedIslands"/>).</summary>
        internal readonly System.Collections.Concurrent.ConcurrentQueue<(string detail, bool failed)> Finished = new();
        /// <summary>The failed islands the progress has counted (RoadGenerationProgress.ReportFinished): among its finished, none complete.</summary>
        internal int ReportedFailed;
        /// <summary>Every island's chosen destinations, in the order the islands were chosen.</summary>
        internal IEnumerable<(string name, Vector3 position, float radius)> AllSelected => Islands.SelectMany(i => i.Locations);
        internal System.Threading.CancellationToken Cancellation;
        internal RoadIslandActivity? Activity;
        internal void Compute() =>
            Run(Building, Workers, Plan, admission =>
            {
                // No island left to publish: the generation fails as one island set's does, and nothing is published.
                var failedHere = FailedIslands.Where(f => !Later.Contains(f.number - 1)).OrderBy(f => f.number).ToList();
                if (Building > 0 && failedHere.Count == Building)
                {
                    // Each island's own fault said, not only the first one's that ends the generation. Only the run's: an island left for later
                    // that failed beside them (StagedIslands, built while the run builds) is the queue's to count.
                    foreach (var (failedNumber, failedIsland, error) in failedHere)
                        Log.LogWarning($"Island {failedIsland.Id} (number {failedNumber} of the {Islands.Count} built) failed while its roads were built; every island failed, so the generation fails and publishes nothing. Cause: {error.GetBaseException().Message}\n{error}");
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failedHere[0].error).Throw();
                }
                Log.LogInfo(admission.Describe(Workers));
            });

        /// <summary>
        /// The island in place <paramref name="number"/> of <see cref="Islands"/>, one the run left for later
        /// (<see cref="Later"/>), built on this thread after the run's first network (staged generation's background run,
        /// StagedIslands), or beside the run's own islands as they are built (a staged first load's starting area), stopped by
        /// <paramref name="stop"/> (its attempt's): the one island body (<see cref="BuildIsland"/>), its number and pitch share
        /// the whole list's, nothing of the run started afresh, inside the background's windows and memory admission
        /// (<see cref="LaterWindows"/>), which every island built at once shares (as many as the background budget holds). It
        /// claims a row of the staged queue's own (StagedIslands.Activity, shown after the run's) and is none of the run's finished islands, and the
        /// run's islands keep their own windows, admission, workers and priority (RoadParallel.OnBackgroundThread). Its pricing takes the workers
        /// its share of the budget gives (RoadParallel.PricingWorkers, never fewer than two where the budget can flex, so its
        /// pricers never change mid-search); its prices are the serial ones whatever the worker count.
        /// </summary>
        internal StagedPublishPrep? BuildLater(int number, System.Threading.CancellationToken stop, CheckpointStore.Kept? resume = null, bool paired = false)
        {
            Routed.TryRemove(number, out _);
            GenerationMemory.IslandAdmission admission = m_later.Enter(World);
            try
            {
                // Its stop wakes it where it waits for memory (the admission), as a run's cancel wakes its islands.
                using (stop.Register(admission.Wake))
                {
                    BuildIsland(number, PitchShares()[number], admission, stop, resume, background: true, paired: paired);
                    int tag = number + 1;
                    if (stop.IsCancellationRequested || FailedIslands.Any(f => f.number == tag))
                        return null;
                    return PrepareStagedPublish(Rules, tag, stop);
                }
            }
            finally { m_later.Exit(); }
        }

        /// <summary>The background's windows (<see cref="BuildWindows"/>) and memory admission, opened by the first island left
        /// for later that starts and closed by the last one of those being built at once to end, on its own thread
        /// (<see cref="BuildLater"/>): islands built at once read one opening, as a run's islands do.</summary>
        private sealed class LaterWindows
        {
            private readonly object _gate = new();
            private int _building;
            private BuildWindows? _open;

            internal GenerationMemory.IslandAdmission Enter(WorldGenerator world)
            {
                lock (_gate)
                {
                    if (_building++ == 0)
                    {
                        try { _open = BuildWindows.Open(world); }
                        catch { _building--; throw; }
                    }
                    // What a run's windows held while it built beside these (its layouts laid ahead, its admission's place) is
                    // taken once the run has closed them.
                    else _open!.TakeOverFromTheRun();
                    RoadParallel.IslandStarts();
                    return _open!.Admission;
                }
            }

            internal void Exit()
            {
                lock (_gate)
                {
                    if (--_building > 0)
                    {
                        RoadParallel.IslandDone();
                        RoadStairRuns.LayoutsAhead.Wake();
                        return;
                    }
                    BuildWindows? open = _open;
                    _open = null;
                    // None is being built: an island whose start was stopped before it counted itself done counts no more.
                    RoadParallel.Islands(0);
                    open?.Close();
                }
            }
        }

        private readonly LaterWindows m_later = new();

        /// <summary>
        /// <paramref name="islands"/> islands built on up to <paramref name="workers"/> workers, in the order and with the pitch
        /// shares <paramref name="plan"/> gives, with the windows every island's build reads opened round them and closed by the
        /// run that opened them (<see cref="BuildWindows"/>), and one memory admission; <paramref name="after"/> once every island
        /// has ended, inside them. A run's island building (<see cref="Compute"/>).
        /// </summary>
        private void Run(int islands, int workers, Func<WorldGenerator, (int[] order, float[] pitchShares)> plan,
            Action<GenerationMemory.IslandAdmission> after)
        {
            // One island at a time to whichever worker is free, in the islands' chosen order (RoadNetworkSelection.Islands:
            // most eligible destinations first). The default partitioning hands each worker a run of islands up front, so
            // a long island could wait behind another on its worker while others stood idle.
            // The last island's stair ladders laid ahead on the workers no other island takes any more (RoadStairRuns.LayoutsAhead).
            RoadParallel.Islands(islands);
            BuildWindows open = BuildWindows.Open(World);
            try
            {
            var (order, pitchShares) = plan(World);
            GenerationMemory.IslandAdmission admission = open.Admission;
            // The islands left for later are weighed and the shares fixed (plan): a staged queue may start them beside these
            // once every one of these is let start (StagedIslands.MayStartAnother).
            m_runIslands = order.Length;
            RunAdmission = admission;
            using (Cancellation.Register(admission.Wake))
            System.Threading.Tasks.Parallel.ForEach(
                System.Collections.Concurrent.Partitioner.Create(order, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = Cancellation },
                (number, state) => BuildIsland(number, pitchShares[number], admission, Cancellation));
            after(admission);
            }
            finally { open.Close(); }
        }

        /// <summary>
        /// The windows every island's build reads, opened round islands being built and closed by who opened them: the game's
        /// river weight read without its shared cache (RiverWeightReads), the generation's memo tables keeping the blocks they let
        /// go of until every worker has stopped (GenerationTables), the stair layouts laid ahead on spare workers
        /// (RoadStairRuns.LayoutsAhead), the blended heights' corner grid and height memo; and the islands' memory admission
        /// (GenerationMemory.IslandAdmission: each island starts only when the machine's available memory holds it; the workers
        /// cap how many build at once; the last island's layouts laid ahead start through it too). Each window is opened inside
        /// the try and closed on its own: a throw in one leaves no other open, and a cancelled run that ends after the next one
        /// starts closes none of the next's.
        /// </summary>
        private sealed class BuildWindows
        {
            private readonly WorldGenerator _world;
            private bool _tables, _rivers;
            private RoadStairRuns.LayoutsAhead.Opening? _ahead;
            private BiomeBlendedHeight.CornerGrid? _corners;
            private BiomeBlendedHeight.HeightsWindow? _heights;
            internal readonly GenerationMemory.IslandAdmission Admission = new(GenerationMemory.AvailableBytes, line => Log.LogInfo(line));

            private BuildWindows(WorldGenerator world) { _world = world; }

            internal static BuildWindows Open(WorldGenerator world)
            {
                var open = new BuildWindows(world);
                try
                {
                    GenerationTables.Begin();
                    open._tables = true;
                    // Each thread laying ahead keeps its own layouts' ground and search sets.
                    open._ahead = RoadStairRuns.LayoutsAhead.Start();
                    open._rivers = RiverWeightReads.Begin(world);
                    open._corners = BiomeBlendedHeight.CornerGrid.Begin(world);
                    open._heights = BiomeBlendedHeight.BeginHeights(world);
                    // The last island's layouts laid ahead start through the same admission (MayLayAhead): a run's, or the
                    // background's while no run's is open (a run's islands keep theirs while background islands start beside them).
                    if (!RoadParallel.OnBackgroundThread || GenerationMemory.IslandAdmission.Running == null)
                        GenerationMemory.IslandAdmission.Running = open.Admission;
                    return open;
                }
                catch { open.Close(); throw; }
            }

            /// <summary>Background windows opened while a run's were open (a staged first load's starting area): its layouts laid ahead
            /// and the admission the last island's layouts and a tight memory's reclaim go through were the run's. Once the run has
            /// closed its windows they are taken here, on a background island's thread as it starts. Under LaterWindows' gate.</summary>
            internal void TakeOverFromTheRun()
            {
                if (_ahead == null) _ahead = RoadStairRuns.LayoutsAhead.Start();
                if (GenerationMemory.IslandAdmission.Running == null) GenerationMemory.IslandAdmission.Running = Admission;
            }

            internal void Close()
            {
                try { RoadStairRuns.LayoutsAhead.Stop(_ahead); }
                finally
                {
                    if (ReferenceEquals(GenerationMemory.IslandAdmission.Running, Admission)) GenerationMemory.IslandAdmission.Running = null;
                    // Only once the island workers (Parallel.ForEach waits for every running island) and the layouts laid
                    // ahead (Stop joins them) have stopped: no table is asked or let go of on another thread after it.
                    try { if (_tables) Log.LogDebug(GenerationTables.End()); }
                    finally
                    {
                        try { if (_rivers) RiverWeightReads.End(_world); }
                        finally
                        {
                            try { BiomeBlendedHeight.CornerGrid.End(_corners); }
                            finally { BiomeBlendedHeight.EndHeights(_heights); }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// The island in place <paramref name="number"/> of <see cref="Islands"/> (its tag <paramref name="number"/> + 1,
        /// CrossIslandReads) built on this thread, its share of the pitch budget <paramref name="pitchShare"/> (<see cref="Plan"/>),
        /// started through <paramref name="admission"/> and stopped by <paramref name="stop"/> (the run's, or a background island's
        /// attempt's): the one body every island of a run is built by (<see cref="Compute"/>, one
        /// to each worker), and the entry an island built after its run's first network takes, under the same preparation. It
        /// starts nothing afresh (ResetGenerationState and PrepareSteps run once a run, never per island) and lets go only of
        /// what is its own as it ends (<see cref="LetGoOfIsland"/>, its admission), so the islands built before it keep their
        /// records, their arrivals among them. A whole world's island that fails is noted (<see cref="FailedIslands"/>) and ends
        /// alone; any other fault, and a cancellation, is thrown to the caller. With <paramref name="resume"/> (a background
        /// island's checkpoint after a load) its routing builds on from there (<see cref="BuildsOn"/>), not from its start.
        /// A <paramref name="background"/> island (one left for later, BuildLater) claims a row of the staged queue's own
        /// (StagedIslands.Activity) and is none of the run's <see cref="Finished"/> (the run's panel counts the run's islands
        /// alone): its end is said in the log.
        /// </summary>
        internal void BuildIsland(int number, float pitchShare, GenerationMemory.IslandAdmission admission, System.Threading.CancellationToken stop,
            CheckpointStore.Kept? resume = null, bool background = false, bool paired = false)
        {
            IslandWork island = Islands[number];
            // An island left for later routes on its own copy (Destinations): a cancel or a fault leaves the run's list as chosen.
            List<(string name, Vector3 position, float radius)> locations = Destinations(number);
            stop.ThrowIfCancellationRequested();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RoadIslandActivity.Token? token = null;
            void Ended(string detail, bool failed)
            {
                if (background) SearchStats.Say($"Staged {detail}");
                else Finished.Enqueue((detail, failed));
            }
            // Let start by the memory available right before the try whose finally lets the next one start (Leave).
            admission.Enter((int)number + 1, stop, background && paired);
            try
            {
            token=background ? StagedIslands.Activity?.TryClaim((int)number+1,locations.Count) : Activity?.Claim((int)number+1,locations.Count);
            IslandActivity=token;
#if ROADS_TESTS
            IslandBuildsForTests?.Invoke(number + 1, background);
#endif
            CrossIslandReads.Current = (int)number + 1;
            IslandMemos.Begin((int)number + 1);
            RoadPitches.BeginIsland((int)number + 1, pitchShare);
            if(Finder!=null) Finder.Activity=token;
            m_islandRoads = 0;
            if (SearchStats.Enabled) SearchStats.ResetThread();
            IslandRoute? from = resume == null ? null : BuildsOn((int)number + 1, resume, Rules);
            GenerateIslandRoads(island.Island, locations, Rules, island.Spawn, island.Radius,
                (kept, tried, count) => SelectReplacements(island.Island, island.Candidates, kept, tried, count, Rules), from);
            stop.ThrowIfCancellationRequested();
            CountDestinationsReached(island.Island, locations, Rules);
            // An island left for later routed on its own copy: what it ended with (its replacements too) is published with it, and
            // only then (TakeRouted, its publish).
            if (!ReferenceEquals(locations, island.Locations)) Routed[number] = locations;
            Ended(SearchStats.Enabled
                ? $"island {number + 1} (id {island.Island.Id}): {m_islandRoads} road(s) from {locations.Count} destination(s) " +
                  $"in {clock.Elapsed.TotalSeconds:F0}s ({SearchStats.BriefThread()}); so far {SearchStats.Brief()}"
                : $"island {number + 1}: {m_islandRoads} road(s) from {locations.Count} destination(s) in {clock.Elapsed.TotalSeconds:F0}s", false);
            }
            catch (Exception error) when (WholeWorld && !RoadParallel.IsStop(error) && !stop.IsCancellationRequested)
            {
                // A whole world's island that fails ends alone: the others build on, and nothing it laid stays in the
                // network they publish (LeaveOutFailedIslands, as the generation completes).
                FailedIslands.Enqueue(((int)number + 1, island.Island, error));
                Ended($"island {number + 1} (id {island.Island.Id}): failed after {clock.Elapsed.TotalSeconds:F0}s, its roads left out ({error.GetBaseException().Message})", true);
            }
            finally
            {
                if (ExistingFinder is RoadPathfinder ef) ef.Activity = null; IslandActivity = null; CrossIslandReads.Current = 0; token?.Finish();
                RoadStairRuns.LayoutsAhead.Drop();
                LetGoOfIsland((int)number + 1, reclaims: !stop.IsCancellationRequested);
                admission.Leave();
                if (!background) RoadParallel.IslandDone();
                RoadStairRuns.LayoutsAhead.Wake();
            }
        }

        /// <summary>Hidden island <paramref name="tag"/> as checkpoint <paramref name="resume"/> left it (a background island built on
        /// after a load, StagedIslands.StartLater): its share of the stores read back (IslandImage.Restore) and its
        /// routing (IslandRoute.Decode), which its routing resumes from. Either failing, for any reason (cut, of another codec,
        /// the stores already holding it, or a fault part way through the read), is said and ends the attempt as a stop does
        /// (CheckpointWriter.Refused): what it read back is forgotten with it and the island is built from its start by its next
        /// attempt, never left failed with half an image read back.</summary>
        internal static IslandRoute BuildsOn(int tag, CheckpointStore.Kept resume, RoadRules rules)
        {
            try
            {
                IslandRoute route = IslandRoute.Decode(resume.Route);
                IslandImage.Restore(tag, resume.Image, rules);
                Log.LogInfo($"Staged island {tag} builds on from its checkpoint {resume.Number}");
                return route;
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                bool unread = e is System.IO.InvalidDataException or System.IO.EndOfStreamException or InvalidOperationException;
                Log.LogWarning($"Staged island {tag} is built from its start: its checkpoint {resume.Number} cannot be built on ({e.Message})" +
                    (unread ? "" : $"\n{e}"));
                throw new CheckpointWriter.Refused(tag, e);
            }
        }

        /// <summary>The islands' numbers (their locations in <see cref="Islands"/>, the chosen order) in the order workers start
        /// them: weighted steep cells descending (Mistlands <see cref="RoadRules.Rules.StartsIslandFirst"/> counted twice, Mountain
        /// <see cref="RoadRules.Rules.HugsSlope"/> counted once: <c>mistlands + steep</c>), breaking ties by total steep cells then
        /// chosen order. Weighting Mistlands ahead of Mountain without a binary tier cliff keeps Mistlands islands early while
        /// preventing large Mountain continents from waiting behind tiny Mistlands islands. Only when several workers build islands
        /// at once: one worker builds them in the chosen order, as it always has. Islands are separate networks
        /// (<see cref="CrossIslandReads"/>), each tagged with its own number whichever starts first, so the order they start in
        /// changes no road.</summary>
        internal int[] StartOrder(WorldGenerator world)
        {
            var order = new int[Islands.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            if (Workers <= 1 || Islands.Count <= 1) return order;
            var weight = new (int mistlands, int steep)[Islands.Count];
            System.Threading.Tasks.Parallel.For(0, Islands.Count,
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = Cancellation },
                i => weight[i] = Later.Contains(i) ? default : StartSteepness(Islands[i].Island, world));
            return SlowestFirst(order, i => weight[i]).ToArray();
        }

        /// <summary><paramref name="places"/> slowest to build first, by what can be read of an island before it is built: its
        /// Mistlands and steep land (<paramref name="weight"/>, <see cref="StartSteepness"/>): ordered by weighted steep cells
        /// descending (<c>mistlands + steep</c>), ties by steep cells then place (the chosen order). The one owner of "which
        /// island takes longest": the order an all-first run's workers start islands in (<see cref="StartOrder"/>) and the
        /// order a staged queue builds islands as near as each other in (StagedIslands.Next). A stable
        /// order: islands of equal weight stay in the chosen order.</summary>
        internal static IEnumerable<int> SlowestFirst(IEnumerable<int> places, Func<int, (int mistlands, int steep)> weight) => places
            .OrderByDescending(i => weight(i).mistlands + weight(i).steep)
            .ThenByDescending(i => weight(i).steep)
            .ThenBy(i => i);

        /// <summary>The weight <see cref="SlowestFirst"/> orders the island in place <paramref name="place"/> by
        /// (<see cref="StartSteepness"/>), read once a run: the islands left for later are weighed on the run's workers before
        /// any island is built (<see cref="WeighLater"/>), a resumed queue's in its preparation; a place not weighed yet is
        /// weighed here, on the caller's thread.</summary>
        internal (int mistlands, int steep) Slowness(int place) => m_slowness.GetOrAdd(place, p => StartSteepness(Islands[p].Island, World));

        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (int mistlands, int steep)> m_slowness = new();

        /// <summary>Whether the island in place <paramref name="place"/> was weighed already (<see cref="Slowness"/>).</summary>
        internal bool Weighed(int place) => m_slowness.ContainsKey(place);

        /// <summary>Every island left for later (<see cref="Later"/>) weighed (<see cref="Slowness"/>) off the main thread, on up to
        /// the run's workers, as the first load's islands start (<see cref="Plan"/>): the staged queue orders them by it without
        /// reading the world on the game's frames. Nothing where none waits (flag off).</summary>
        internal void WeighLater()
        {
            if (Later.Count == 0) return;
            System.Threading.Tasks.Parallel.ForEach(Later.OrderBy(i => i).ToArray(),
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Workers), CancellationToken = Cancellation },
                place => Slowness(place));
        }

        /// <summary>What <see cref="Compute"/> builds: the places in <see cref="Islands"/> it starts, in <see cref="StartOrder"/>
        /// with <see cref="Later"/> left out, and every chosen island's share of the world's pitch budget by its chosen
        /// destinations (RoadPitches.Shares, BeginIsland), by place. Both come from the whole chosen list whatever waits: an
        /// island's number (its place + 1, its tag, CrossIslandReads) and its share are the same built now or later, and the
        /// shares are fixed before any island starts, so they do not depend on which finishes first.</summary>
        internal (int[] order, float[] pitchShares) Plan(WorldGenerator world)
        {
            WeighLater();
            return (StartOrder(world).Where(i => !Later.Contains(i)).ToArray(), PitchShares());
        }

        /// <summary>Every chosen island's share of the world's pitch budget by its chosen destinations, by place (<see cref="Plan"/>):
        /// worked out once, from the destinations as chosen, before any island is built, and fixed for the run from then on
        /// (<see cref="SavedPitchShares"/>), so an island built later (staged generation) gets the share it gets built first,
        /// whatever replacements the islands built before it added to their lists; a resumed queue's, as saved.</summary>
        internal float[] PitchShares() => SavedPitchShares ??= RoadPitches.Shares(Rules, Islands.Select(i => i.Locations.Count).ToList());

        /// <summary>The run's fixed pitch shares (<see cref="PitchShares"/>): set at their first use, or by a resumed staged queue's
        /// record (StagedQueueRecord, <see cref="BeginStagedResume"/>), whose chosen list is not built again.</summary>
        internal float[]? SavedPitchShares;

        /// <summary>The destinations island <paramref name="number"/> is routed on (<see cref="BuildIsland"/>): an island left for
        /// later (staged generation, <see cref="Later"/>) gets its own copy, so replacements a cancelled or failed attempt added
        /// never become its chosen destinations (nor are saved as them, StagedIslands.Record) and its next attempt starts from the
        /// list as chosen; what a whole build ended with is its list from its publish (<see cref="TakeRouted"/>); every other island routes on the run's list, as it always has.</summary>
        internal List<(string name, Vector3 position, float radius)> Destinations(int number) =>
            Later.Contains(number) ? new List<(string name, Vector3 position, float radius)>(Islands[number].Locations) : Islands[number].Locations;

        /// <summary>The destinations each island left for later ended its build with (<see cref="BuildIsland"/> on its own copy,
        /// <see cref="Destinations"/>): its chosen ones and the replacements its routing added, by place. Set as its work ends
        /// whole, never by a cancelled or failed attempt.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<(string name, Vector3 position, float radius)>> Routed = new();

        /// <summary>Island <paramref name="number"/> published (RoadNetworkGenerator.PublishStagedIsland, once it joined the network,
        /// main thread): its destinations become those it routed on (<see cref="Routed"/>), as a whole world's island's are its
        /// list with its replacements, so the run's list (<see cref="AllSelected"/>) is the one an all-first build ends with.
        /// Nothing where its build ended with nothing new.</summary>
        internal void TakeRouted(int number)
        {
            if (!Routed.TryRemove(number, out var routed)) return;
            Islands[number].Locations.Clear();
            Islands[number].Locations.AddRange(routed);
        }
    }

    /// <summary>How much of <paramref name="island"/> is Mistlands: its cells (each the same area) whose biome is the Mistlands,
    /// by the one owner of "this is Mistlands" (<see cref="StairKit.MistlandsKitBelongs"/>), read where the island's cell
    /// stands.</summary>
    internal static int MistlandsCells(Island island, WorldGenerator world) => StartSteepness(island, world).mistlands;

    /// <summary>Mistlands (<see cref="RoadRules.Rules.StartsIslandFirst"/>) and total steep
    /// (<see cref="RoadRules.Rules.StartsIslandFirst"/> or <see cref="RoadRules.Rules.HugsSlope"/>) cell counts on
    /// <paramref name="island"/>, for <see cref="GenerationWork.StartOrder"/>.</summary>
    internal static (int mistlands, int steep) StartSteepness(Island island, WorldGenerator world)
    {
        int mistlands = 0, steep = 0;
        foreach (KeyValuePair<Heightmap.Biome, int> read in RoadBiome.CellsOf(world, island, 1))
        {
            RoadRules.Rules biome = RoadRules.For(read.Key);
            if (biome.StartsIslandFirst) { mistlands += read.Value; steep += read.Value; }
            else if (biome.HugsSlope) steep += read.Value;
        }
        return (mistlands, steep);
    }

    internal static void CompleteGeneration(GenerationWork work, RoadRules rules)
    {
        // Before anything reads the finished network: a failed island's part of it is gone.
        LeaveOutFailedIslands(work, rules);
        LocationLevelling.Unseal();
        ReportMissesAfterSealing();
        DropBuriedPieces(rules);
        LogTerrainMemoCounters();

        TimeSpan elapsed = DateTime.Now - work.StartTime;
        if (work.OneIsland)
        {
            Island island = work.Islands[0].Island;
            work.Summary =
                $"Island {island.Id} ({island.ApproxArea / 1_000_000f:F1}km²): " +
                $"{work.Islands[0].Locations.Count} locations, {m_roadsGeneratedCount} roads, " +
                $"{RoadSpatialGrid.Statistics.LengthText()} in {elapsed.TotalSeconds:F1}s; " +
                $"{m_destinationsConnected}/{m_destinationsSelected} destinations connected ({m_reachedOffLevel} off level), " +
                $"{m_roadsWithNoRoute} attempt(s) found no route" +
                (m_refusalReasons.IsEmpty ? "" : "; refused when built: " + string.Join("; ",
                    System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderByDescending(m_refusalReasons, kv => kv.Value), kv => $"{kv.Value} {kv.Key}")));
            // Also to the log: a console answer is lost when the command outlives
            // the caller's timeout, and a check needs a line to wait for.
            Log.LogInfo($"Island regenerated: {work.Summary}");
        }
        Log.LogInfo($"Roads done: {m_roadsGeneratedCount} road(s), " +
                    $"{RoadSpatialGrid.Statistics.LengthText("F1",1000f," km")}, connecting " +
                    $"{m_destinationsConnected} of {m_destinationsSelected} destination(s), " +
                    $"in {elapsed.TotalSeconds:F0}s.");
        int unconnected = m_destinationsSelected - m_destinationsConnected;
        Log.LogDebug($"  {m_carriedToEdge} road end(s) carried on from a location's ring to its edge, level with it (a location with no flat nor landing).");
        Log.LogDebug($"  {m_reachedOffLevel} destination(s) reached off level: no road could arrive level with them, so on the fallback a road ending off their level reaches them (outside the Mountains).");
        Log.LogDebug($"  {m_behindRidge} destination(s) left unserved behind a ridge: on the fallback the network in their reach ends behind ground over {RidgeRise(rules):F0} m above it and the location.");
        if (m_destinationsNotPlaced > 0)
            Log.LogDebug($"  {m_destinationsNotPlaced} destination(s) given no road: their landing turns with them and they were not placed before their roads.");
        Log.LogDebug($"{m_replacementsTried} replacement destination(s) tried for the unreached, {m_replacementsReached} reached.");
        if (unconnected > 0)
            // Attempts, not destinations: a location is offered several candidate
            // connections and every one of them can fail before it is given up
            // on, so these are larger than the number left unconnected.
            Log.LogDebug($"  {unconnected} destination(s) left unconnected after every candidate was tried: " +
                        $"{m_roadsWithNoRoute} attempt(s) found no route, " +
                        $"{m_roadsRefusedForGrade} could not be built (grade, turn room, footprint or water).");
        if (SearchStats.Enabled)
        {
            List<RoadSpatialGrid.Junction> junctions;
            lock (RoadSpatialGrid.RecordGate) junctions = new List<RoadSpatialGrid.Junction>(RoadSpatialGrid.Junctions);
            if (junctions.Count > 0)
                // Where a road took another's height: the largest fills are where to look for
                // ridges (at 896,4416 a junction created a large earthwork ridge that looked bad).
                // Each stretch's pull and fill are its own extremes, each at its own point.
                Log.LogInfo($"  Junctions (step {work.Rules.JunctionStep:0.##} m): {junctions.Count} stretch(es) held to a road already laid; " +
                    FormattableString.Invariant($"pulled over 2 m {junctions.Count(j => FloatBits.Abs(j.Pull) > 2f)}, over 4 m {junctions.Count(j => FloatBits.Abs(j.Pull) > 4f)}; ") +
                    FormattableString.Invariant($"fill over 2 m {junctions.Count(j => j.Fill > 2f)}, over 4 m {junctions.Count(j => j.Fill > 4f)}; ") +
                    "pulled over 2 m by location: " + string.Join(", ", junctions.Where(j => FloatBits.Abs(j.Pull) > 2f).GroupBy(j => j.Where).Select(g => $"{g.Key} {g.Count()}")) + "; " +
                    "most fill (and the stretch's greatest pull from the road's own profile): " +
                    string.Join(", ", junctions.Where(j => !float.IsNaN(j.Fill)).OrderByDescending(j => j.Fill).Take(12)
                        .Select(j => FormattableString.Invariant($"({j.FillAt.x:F0}, {j.FillAt.y:F0}) {j.Fill:+0.0;-0.0} m, pulled {j.Pull:+0.0;-0.0} at ({j.PullAt.x:F0}, {j.PullAt.y:F0})"))));
        }
        if (!m_refusalReasons.IsEmpty)
            Log.LogDebug("  Roads refused when built, by rule: " + string.Join("; ",
                System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderByDescending(m_refusalReasons, kv => kv.Value), kv => $"{kv.Value} {kv.Key}")));
        GenerationScratch.FlushAllCounters();
        if (work.Rules.EarthworkCapped)
        {
            Log.LogDebug($"  Earthwork cap {work.Rules.EarthworkCap:F0} m: {m_earthworkReroutes} road(s) re-routed round deep cuts or fills, {m_earthworkUnavoided} refused as still past it, {m_earthworkFinished} as finished (landed, levelled for a staircase or carried on) past it; {m_pullReroutes} re-routed round a stretch held over {HoldPullLimit:F0} m off its profile to a road already laid; {m_ridgeReroutes} re-routed off a trench or ridge, {m_ridgeStairs} onto stairs");
            Log.LogDebug($"  Earthwork measured across the road's width: {System.Threading.Interlocked.Read(ref s_earthworkCalls)} call(s), {System.Threading.Interlocked.Read(ref s_earthworkPoints)} point(s), {System.Threading.Interlocked.Read(ref s_earthworkFits)} writer's vertex fit(s), {System.Threading.Interlocked.Read(ref s_earthworkReads)} ground read(s), {System.Threading.Interlocked.Read(ref s_earthworkReads) - System.Threading.Interlocked.Read(ref s_earthworkKnown)} of them from the ground (the rest the 1 m lattice's, RoadStairRuns.GroundAtVertex)");
        }
        if (work.Rules.BridgeEndsToWater)
            Log.LogDebug($"  Bridge ends walked in off land above the deck: {m_offLandEnds}; deck line through the ground ({RoadCrossingDetector.DeckLineStep:0} m samples, candidates included): {RoadCrossingDetector.DeckLineWalkedIn} bridge(s) ended at the first dry ground, {RoadCrossingDetector.DeckLineRefused} refused, {RoadCrossingDetector.DeckLineSpanDropped} ford span(s) laid as another style");
        if (work.Rules.Shallows)
        {
            int sr = 0, sw = 0, ss = 0;
            lock (m_recordGate)
                foreach (var c in m_roadCrossings)
                    if (c.Shallow) { if (c.Style == FordStyle.Raise) sr++; else if (c.Style == FordStyle.Wade) sw++; else ss++; }
            Log.LogDebug($"  Shallow-water fords (pools the road walks): {sr} raised, {sw} waded, {ss} spanned");
        }
        if (work.Rules.CorridorOn)
            Log.LogDebug($"  Corridor snap (a road alongside another merges onto it, within {work.Rules.CorridorSnap:F0} m): {m_corridorSnapped} waypoint(s) moved, {m_chainsShared} chain(s) of crossings shared, candidates included; second roads at a location already served, duplicates of its way in: {m_sameSideDropped} on the same side and {m_joiningDropped} joining it straight away dropped (their other end reached too), {m_sameSideFromItsRoad} on the same side searched again from its road instead (their other end not reached), {m_sameSideFromItsRoadRefused} refused so; kept at its ring meeting the road serving it: {m_ringKeptDropped} dropped, {m_ringKeptFromItsRoad} searched again from that road, {m_ringKeptFromItsRoadRefused} refused so; kept at its ring meeting it farther: {m_ringFartherFromItsRoad} searched again from that road, {m_ringFartherKept} refused so and kept their own way in");
        if (!RoadSpatialGrid.BendFallbacks.IsEmpty)
            Log.LogDebug("  Bend rounding refused with full arcs (plans, trials included): " + string.Join(", ",
                System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadSpatialGrid.BendFallbacks, kv => kv.Key.Item1.ToString() + kv.Key.Item2),
                    kv => $"{(kv.Key.Item1 == RoadSpatialGrid.BendStage.Least ? "least arcs" : "corners kept")} after '{kv.Key.Item2}' {kv.Value}")));
        if (RoadSwitchbacks.JunctionRadius(work.Rules) > 0f)
            Log.LogDebug($"  Junction fillets (a road's end carried onto the road it joins, its inside corners filled to a {RoadSwitchbacks.JunctionRadius(work.Rules):F0} m curve): {m_junctionFills} junction(s)");
        // A staged run's network is whole only once its queue is empty: the survey is said then (StagedIslands.Tick).
        if (!StagedIslands.Holds) LogStairEnds(rules);
        Log.LogDebug($"  Staircase start pads (the road levelled where a staircase starts at its end, RoadEndRing.PadUnder): {RoadStairRuns.PadsAtFeet} at feet, {RoadStairRuns.PadsAtTops} at tops; not laid: "
            + (RoadStairRuns.PadsRefused.IsEmpty ? "none" : string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadStairRuns.PadsRefused, kv => kv.Key, StringComparer.Ordinal), kv => $"{kv.Key} {kv.Value}")))
            + $"; roads refused for a start pad dug away by its own staircase's cuts (RoadEndRing.DugAway): {PadsDugAwayRefused}");
        Log.LogDebug($"  [FINISHED] roads refused on the finished ground (FinishedRefusal): {FinishedGradeRefused} past the grade cap, {FinishedWalkRefused} a step no one walks up, {FinishedEndRefused} a structure end of their own not walked onto, {FinishedSpoilsRefused} spoiling a road or a structure end laid before them; {FinishedLaidAlreadyFailing} laid stretch(es) or end(s) already past the rules without the road (not judged); {FordEdgeRetried} waded shallow ford treatment(s) refused at a commit, {FordEdgeBuilt} road(s) then built, {FordEdgeSearchedRound} waded river ford(s) searched round");
        Log.LogDebug($"  Staircase end floors carried over by the road to the landing row next to the stair (RoadStairRuns.CarryRoadOntoStairs): {RoadStairRuns.FeetCarriedOnto} feet, {RoadStairRuns.TopsCarriedOnto} tops; ends (every lay tried) with 1/2/3/4+ floor rows {string.Join("/", RoadStairRuns.EndsByFloorRows)}, tried {RoadStairRuns.EndsTried}, carried {RoadStairRuns.EndsCarried} (one landing row kept); {RoadStairRuns.RoadOntoCalls} road(s) tried onto an end, {RoadStairRuns.RoadOntoUnplanned} refused before planning, {RoadStairRuns.CarriesReused} end(s) decided again from this generation's cache; kept (every lay tried): "
            + (RoadStairRuns.EndFloorsKept.IsEmpty ? "none" : string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadStairRuns.EndFloorsKept, kv => kv.Key, StringComparer.Ordinal), kv => $"{kv.Key} {kv.Value}"))));
        Log.LogDebug(FormattableString.Invariant($"  One road (RoadRide): {RoadRide.RiddenMetres:F0} m of planned road riding the network left to the road laid there, {RoadRide.CrossingsRidden} crossing(s) left to the road that built them, {RoadRide.CaughtAtCommit} ridden stretch(es) caught at the commit"));
        LogDoors();
        LogReverseLeg();
        Log.LogDebug($"  Cross-island reads (an island worker's reads that passed over a road point, ride line, staircase, crossing or viaduct another island committed; islands build as separate networks): {CrossIslandReads.Describe()}");
        Log.LogDebug($"  Structure ends met by earthwork (their landing filled over ground under the road's floor, StructureEnds.MeetEnds): {m_endEarthworks}; left from their landing pad off their line: {m_endPads}; on a landing shared with the next structure: {m_endShared}; where the road's last point stands, off their line: {m_endStands}; steps laid at them: {m_endSteps}; ends with none, one, more: {m_endFlat}/{m_endOneStep}/{m_endMoreSteps}; structures with both ends stepped, both flush, one of each (StructureEnds.Pair): {m_pairsStepped}/{m_pairsFlush}/{m_pairsOneSided}; ends met by steps up from their deck: {m_endUp}");
        Log.LogDebug($"  Staircase feet kept on the shorter flight, their road's landing raised to them (StairLayout.StairsDownTo): {RoadStairRuns.FootLandingsRaised}; roads laid again with the stair added (RoadNetworkGenerator.WithStairsAdded): planning {m_stairsAddedPlanning} ({m_stairsAddedPlanningSaved} then planned), commit {m_stairsAddedCommit} ({m_stairsAddedCommitSaved} then built)");
        Log.LogDebug($"  Roads laid again with a foot's unburied sunk step dropped (RoadNetworkGenerator.WithSunkFeetDropped): {m_sunkFeetDropped} ({m_sunkFeetDroppedSaved} then passed)");
        Log.LogDebug($"  Staircase feet carried to a crossing's end (RoadStairRuns.EndUnderFoot): {RoadStairRuns.FeetLoweredToEnds}; of them met on a stair sunk into the road under the foot (StairLayout.FootToRoad): {RoadStairRuns.FeetSunkAtEnds}, sunk stairs laid for it: {RoadStairRuns.SunkStairsLaid}");
        Log.LogDebug($"  Staircase tops met at a crest (RoadStairRuns.JoinCrest, StairLayout.JoinTops, each try): {RoadStairRuns.TopJoinsSnapped} joined by a snapped run, {RoadStairRuns.TopJoinsClipped} by a clip ({RoadStairRuns.TopJoinsAsTheyStand} as they stand, {RoadStairRuns.TopJoinsClipSunk} on a stair sunk into the top floor under it), {RoadStairRuns.TopJoinsRefused} refused; ridge meets laid back to back (searched down from the first's top): {RoadStairRuns.RidgesSnapped}");
        Log.LogDebug($"  [GEOM4M] Staircase ends met on their ring by an outer lane (RoadEndRing.LaneAside), each lay kept: {RoadStairRuns.LaneStarts} set off, {RoadStairRuns.LaneArrivals} arrived; staircases with a small-piece join (StairLayout.JoinTops, StairKit.HalfFloor): {RoadStairRuns.SmallPieceJoins}, small pieces laid: {RoadStairRuns.SmallPieces}");
        foreach (string line in StructureEnds.GateSummary()) Log.LogDebug(line);
        if (RoadsLog) LogUnderpasses();
        Log.LogDebug($"[ENDCUT] ways refused for their flight in a trench (StructureEnds.StepsCutFits), at the search and the build: {StructureEnds.StepsCutTrenchRefused}; ways refused for a step on a stored road (StructureEnds.StepsOnARoad) {StructureEnds.StepsOnARoadRefused}; flush ways refused for their landing on a ridge (StructureEnds.FlushEarthFits) {StructureEnds.FlushRidgeRefused}, in a trench {StructureEnds.FlushTrenchRefused}");
        Log.LogDebug($"[STAIRRIDGE] staircase rows not fitted for the ridge their walk builds (StairLayout.RidgeOnItsWalk, RoadRidges.OnAWalk) {StairLayout.RidgeRows}, for its trench {StairLayout.TrenchRows}");
        Log.LogDebug($"[ENDPRICE] at the build, each time a crossing's ends are met: ends low the up way with no step up landing (flush without the low price) {StructureEnds.LowUpRepriced}, met another way for it {StructureEnds.LowUpRepricedMoved}; ends low the down way with no step down landing {StructureEnds.LowDownRepriced}, met another way for it {StructureEnds.LowDownRepricedMoved}; pairs whose ends' own cheapest ways go down and up {StructureEnds.PairOpposite}, met another way as a pair {StructureEnds.PairOppositeMoved}; roads the planner refused at a pair's choice planned again with its next combinations {StructureEnds.PairRetried} ({StructureEnds.PairRetryPlans} plans), planned so {StructureEnds.PairRetryPlanned}; roads refused at their commit for an end not walked onto, laid again with its pair's next combinations {StructureEnds.PairRetriedFinished}, built so {StructureEnds.PairRetryFinishedBuilt}");
        Log.LogDebug($"[ENDFIXED] ways judged to a fixed point {StructureEnds.FixedJudged}, refused at the search {StructureEnds.FixedRefusedSite} and at the build {StructureEnds.FixedRefusedBuild} (past the earthwork cap); stretches the planner refused on its own, left to the build {StructureEnds.FixedPlannerRefused}");
        Log.LogDebug($"[VEND] short deck flights laid with their roads: {m_deckFlights} ({m_bridgeDeckFlights} off bridge decks)");
        Log.LogDebug($"[STAIRS] staircases onto placed Locations' landings: refused for their ends {EntryStairsEndsRefused}, refused as laid but passed with their road's end held to the foot's walk {EntryFeetHeld}");
        Log.LogDebug($"[STAIRS] support shortfalls this generation (StairSupport): {StairSupport.Unheld} walking pieces unheld, {StairSupport.ShortWalls} wall cells stopped short, {StairSupport.Fell} support pieces left out (the game's support rule would break them), {StairSupport.Weak} walking pieces held under the margin");
        LogClips();
        Log.LogDebug(FormattableString.Invariant($"[VEND] short ends met by a flight up or down: priced in the search (StructureEnds.Priced) {StructureEnds.PricedAsked}, afresh {StructureEnds.PricedFresh}, refused afresh: not reached {StructureEnds.PricedNotReached}, off the deck {StructureEnds.PricedOffTheDeck}, in water, a location, kept ground or the deck's model {StructureEnds.PricedBlocked}, cut past the cap {StructureEnds.PricedOverCap}, climbing past the most {StructureEnds.PricedPastMost}; tried at commit (StructureEnds.ShortFlight) {StructureEnds.ShortFlightsSearched}, laid {StructureEnds.ShortFlightsLaid}, not reached {StructureEnds.ShortFlightsNotReached}, off the deck {StructureEnds.ShortFlightsOffTheDeck}, in water, a location or kept ground {StructureEnds.ShortFlightsBlocked}, cut past the cap {StructureEnds.ShortFlightsOverCap}, climbing past the most {StructureEnds.ShortFlightsPastMost}; at commit where the search's price said otherwise: priced but refused laid {StructureEnds.PricedRefusedAtCommit}, refused priced but laid {StructureEnds.RefusedPricedLaid}; lays {StructureEnds.ShortFlightTicks * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s summed over threads"));
        if (RoadsLog) Log.LogDebug($"[STAIRS] staircase searches: {StairLayout.SearchCost()}");
        if (RoadsLog)
        {
            // Search counters (log only): every layout search by who asked, kept or not, and the retries' counts.
            foreach (string line in StairLayout.SearchTally(StairStructures.Runs)) Log.LogDebug(line);
            Log.LogDebug($"[STAIRS] search tally relays: PadsKeptRelaid {RoadStairRuns.PadsKeptRelaid}, PlainAfterPad {RoadStairRuns.PlainAfterPad}, TrenchRefused {RoadStairRuns.TrenchRefused}, KitsRelaid {RoadStairRuns.KitsRelaid}, RidgeTopsRoaded {RoadStairRuns.RidgeTopsRoaded}, FeetFacedFreely {RoadStairRuns.FeetFacedFreely}, MergesFreeSkipped {RoadStairRuns.MergesFreeSkipped}, ShapedOverCap {RoadStairRuns.ShapedOverCap}, LoneShortFlightsRefused {RoadStairRuns.LoneShortFlightsRefused}");
        }
        if (RoadsLog && RoadStairRuns.FoundAmongBodies is var (amongPlans, amongRows, amongLocations))
            Log.LogDebug($"[STAIRS] layouts handed out again among other bodies, the same where their searches read them: {amongPlans} road staircases, {amongRows} laid on from a row, {amongLocations} approach legs");
        if (RoadsLog)
            Log.LogDebug($"  Crossing ends: searched again round a crossing with an end no way of meeting reaches {m_crossingsUnmetSearchedRound} ({m_gridFallbacks} of them on a knight's heading, the site searched again on the grid's headings), refused with one past those searches {m_bridgeEndsUnmet}; viaducts: {m_viaductsLaid} Mistlands viaduct(s) laid over dry valleys (DvergrViaduct), searched again without one the built road did not allow {m_viaductsRefusedAtEnds}; bridges and spans the built road does not allow (road under the deck): searched again without one {m_builtSearchedRound}; crossings the built road does not allow, refused with one past those searches {m_builtRefused}; bridges and spans in a location their road does not go to: searched again without one {m_inLocationSearchedRound}, refused with one past those searches {m_inLocationRefused}; bridges and spans no kit stands in: searched again without one {m_noKitSearchedRound}, refused with one past those searches {m_noKitRefused}; the ground under another road's bridge or staircase: first planned changing it {m_keptClearSearched}, refused for it {m_keptClearRefused}, refused for writing ground not known under it {m_unknownGroundRefused}");
        if (RoadsLog)
        {
            // The kits' shares outside the Mistlands, counted over the sites: each the kit it has, or the one its first build
            // would choose among the kits installed now (BridgeStructures.KitFor).
            int rail = 0, braced = 0, stone = 0;
            List<RoadCrossing> sites;
            lock (m_recordGate) sites = BridgeLayout.DistinctSites(m_roadCrossings);
            foreach (RoadCrossing c in sites)
            {
                BridgeStructures.Kit? kit = BridgeStructures.KitFor(c, GenerationWorld, rules);
                if (kit == BridgeStructures.Kit.WoodRail) rail++;
                else if (kit == BridgeStructures.Kit.WoodBraced) braced++;
                else if (kit == BridgeStructures.Kit.Stone) stone++;
            }
            Log.LogDebug($"  Bridge kits outside the Mistlands (as first built with the kits installed now): {rail} WoodRail, {braced} WoodBraced, {stone} Stone");
        }
        Log.LogDebug($"  Seams between pieces (road, raised ford, wade) shaped as one line (plans, trials included): {m_seamsRounded} seam(s) in {m_seamGroupsRounded} group(s) rounded, {m_seamGroupsLeft} group(s) left as they met");
        if (work.Rules.Sway > 0f)
        {
            Log.LogDebug($"  Sway before crossings (searched roads through standing water, candidates included): {m_shapedFirst} shaped first, {m_shapedFirstFellBack} where the plain line was kept");
            Log.LogDebug($"  Sway (planned pieces, candidates included): kept {RoadSpatialGrid.SwayKept} ({RoadSpatialGrid.SwayKeptHeld} with it held round the stretches at fault, {RoadSpatialGrid.SwayKeptRoundCorner} with it held round a corner kept clear of a location), dropped as refused {RoadSpatialGrid.SwayRefused}, dropped for more earth {RoadSpatialGrid.SwayMoreEarth}; not swayed: plain refused too {RoadSpatialGrid.SwayPlainRefusedToo}, too short to sway {RoadSpatialGrid.SwayTooShort}, resampled with nothing to sway {RoadSpatialGrid.SwayNothingSwayed}, dropped by keep-clear {RoadSpatialGrid.SwayDroppedByKeepClear}; full sway to {RoadWiggle.Flat:P0} ground grade, {RoadWiggle.SlopeFloor:P0} of it at the {RoadGrade.Configured:P0} cap, meander fades out at {RoadPathfinder.MeanderFlat:P0}");
            Log.LogDebug($"  Sway on slopes (kept plans, over {RoadWiggle.Flat:P0} grade and more than 1 m off the plain line): {RoadSpatialGrid.SlopeSwayPlans} plan(s), metres by grade band 12-20%: {RoadSpatialGrid.SlopeSwayMillimetres[0] / 1000}, 20-28%: {RoadSpatialGrid.SlopeSwayMillimetres[1] / 1000}, over 28%: {RoadSpatialGrid.SlopeSwayMillimetres[2] / 1000}");
        }
        if (work.Rules.Pitches)
        {
            Log.LogDebug($"  Climbs too steep for their rests under the grade cap (refused, trials too): {RoadPitches.ClimbsTooSteepForRests}");
            var (pitchCount, pitchMetres, pitchLongest) = RoadPitches.Stored();
            Log.LogDebug(FormattableString.Invariant(
                $"  Last-resort pitches: {pitchCount} stored, {pitchMetres:F1} m (budget {work.Rules.PitchBudget:F0} m), longest {pitchLongest:F1} m; climbs planned with one (trials too) {RoadPitches.PitchClimbs}; destinations tried again {m_lastResortDestinations}, reached {m_lastResortReached}; viaduct ends tried again {m_viaductEndsTriedAgain}, planned {m_viaductEndsPlanned}"));
        }
        if (m_componentStitchAttempts > 0)
            Log.LogDebug($"  Component stitches: {m_componentsStitched} stitched of {m_componentStitchAttempts} candidate pair(s)");
        if (work.Rules.JunctionLanding > 0f)
            Log.LogDebug($"  Location ends on a level landing (held at the location's ground, RoadPitches.ApplyJunctionLanding): {RoadSpatialGrid.LocationLandingsStored}");
        if (SearchStats.Enabled)
        {
            Log.LogInfo($"  Crossing reads: {CrossingReads}");
            foreach (string line in SearchStats.Describe())
                Log.LogInfo("  " + line);
        }
        if (RoadsLog) LogStairs();
        Log.LogDebug("  Staircases refused across their road: " + RoadStairRuns.AcrossCounts());
        LogSqueeze();
        LogGenerationStats(m_roadsGeneratedCount, elapsed);

        StairStructures.SortCanonical();
        SortRecordsCanonical();
        RoadSpatialGrid.FinalizeRoadNetwork();
        
        // A staged queue's islands plan on round the same zones (NetworkCutoff.PlanStaged), those being built beside the run too.
        NetworkCutoff.UseNewNetwork(keepsPlanning: StagedIslands.Holds);
        RoadNetworkPersistence.NetworkGenerated(work.Rules);
        m_roadsGenerated = true;
        m_networkDirty = true;
        work.Published = true;
        // A staged queue that took the prepared session (StagedIslands.Take) keeps its searches for the islands left for later,
        // and the fills' record, which those islands' stitches read (RoadJunctionFillet.LetGo). Otherwise neither outlives the stitches.
        if (!StagedIslands.Holds)
        {
            ReleasePathfinders();
            RoadJunctionFillet.Reset();
        }
        
        RoadNetworkPersistence.EnsureMetadataInstance();
    }

    /// <summary>
    /// Publish inputs precomputed on a staged island's worker thread inside <see cref="CrossIslandReads.On{T}"/>:
    /// settled staircases, structure reach zones, and planned bridge/stair pieces matching a cold
    /// <see cref="StructurePlans"/> rebuild after <see cref="StairStructures.FoldStaged"/>.
    /// </summary>
    internal sealed class StagedPublishPrep
    {
        internal readonly HashSet<Vector2s> Reach;
        internal readonly List<StructurePiece>? BridgePieces;
        internal readonly List<StructurePiece>? StairPieces;
        internal readonly WorldGenerator? PlannedWorld;

        internal StagedPublishPrep(
            HashSet<Vector2s> reach,
            List<StructurePiece>? bridgePieces,
            List<StructurePiece>? stairPieces,
            WorldGenerator? plannedWorld)
        {
            Reach = reach;
            BridgePieces = bridgePieces;
            StairPieces = stairPieces;
            PlannedWorld = plannedWorld;
        }
    }

    /// <summary>
    /// Settles hidden island <paramref name="tag"/>'s staircases on the finished ground (<see cref="DropBuriedPieces"/>),
    /// computes the zones its structures reach (<see cref="ManualRoads.StairZones"/> and planned bridge zones), and
    /// pre-plans its bridges and staircases with its settled ground held locally (<see cref="StructureGround.WithTemporaryHeld"/>).
    /// Runs on the island's worker thread while <paramref name="tag"/> is still hidden, or on demand if
    /// <see cref="PublishStagedIsland(GenerationWork, int, Func{Vector2, bool})"/> is called without precomputed work.
    /// </summary>
    internal static StagedPublishPrep PrepareStagedPublish(RoadRules rules, int tag, System.Threading.CancellationToken stop = default) =>
        CrossIslandReads.On(tag, () =>
        {
            stop.ThrowIfCancellationRequested();
            DropBuriedPieces(rules, tag);
            stop.ThrowIfCancellationRequested();

            List<StairRun> islandRuns = StairStructures.Runs.Where(r => r.Island == tag).ToList();
            islandRuns.Sort(StairStructures.CompareCanonical);
            List<RoadCrossing> islandCrossings = CrossingsSnapshot().Where(c => c.Island == tag).ToList();
            islandCrossings.Sort(CompareCrossingsCanonical);
            List<RoadCrossing> distinctSites = BridgeLayout.DistinctSites(islandCrossings);

            var reach = new HashSet<Vector2s>();
            ManualRoads.StairZones(islandRuns, reach);
            WalkOn.AddZones(reach, island: tag);

            WorldGenerator? world = WorldGenerator.instance;
            if (world == null)
                return new StagedPublishPrep(reach, null, null, null);

            int seed = world.GetSeed();
            bool sameRules = Equals(rules, RoadRules.OfNetwork);
            var bridgePieces = sameRules ? new List<StructurePiece>() : null;
            var stairPieces = sameRules ? new List<StructurePiece>() : null;

            using (StructureGround.WithTemporaryHeld(islandRuns))
            {
                foreach (RoadCrossing crossing in distinctSites)
                {
                    stop.ThrowIfCancellationRequested();
                    List<StructurePiece> planned = BridgeStructures.PlanCrossing(crossing, world, seed, rules);
                    reach.UnionWith(StructurePlans.ZonesOf(planned, debris: true));
                    bridgePieces?.AddRange(planned);
                }

                if (stairPieces != null)
                {
                    foreach (StairRun run in islandRuns)
                    {
                        stop.ThrowIfCancellationRequested();
                        stairPieces.AddRange(StairStructures.PlanRun(run, world));
                    }
                }
            }

            return new StagedPublishPrep(reach, bridgePieces, stairPieces, world);
        });

    /// <summary>
    /// Island <paramref name="tag"/> of <paramref name="work"/>, built hidden while the game played (staged generation,
    /// StagedIslands), published in one main-thread step as an append to the network, never as a new network:
    /// its staircases settled on the finished ground (<see cref="DropBuriedPieces"/>), structure reach, and planned pieces are
    /// prepared on the worker thread while hidden (<see cref="PrepareStagedPublish"/>) or on demand when not precomputed; then
    /// everything it staged joins the published stores (the folds, in their one order), it is shown, the records are put in
    /// their canonical order, its structures enter the plans incrementally without invalidating cached islands, and it joins
    /// the grid as one append (RoadSpatialGrid.AppendIsland: one version, the bake and the clearing owing its zones alone). The
    /// network is saved in full from then on, the loaded zones it is owed are written, and the peers are sent it once when the
    /// version moved.
    /// Not UseNewNetwork, not NetworkGenerated, not ReleasePathfinders: the queue's session goes on (StagedIslands.Release).
    /// A fault is treated as a run's end treats one (RoadLifecycleManager.Tick's catch): before the island joins the grid,
    /// everything of it is forgotten by its tag and its land (<paramref name="onLand"/>, <see cref="ForgetStagedIsland"/>, what
    /// the folds joined too) and the fault is returned for the queue to count the island failed (StagedIslands.Finish); once it
    /// joined, it is kept (the loaded zones may already hold its terrain and bridges), the fault said, and what it skipped
    /// tried once more (<see cref="Owed"/>): the peers still sent it, the loaded zones still given its terrain and bridges. Never thrown: the publish runs from the queue's frame and from the save's seam alike. Null when published.
    /// </summary>
    internal static Exception? PublishStagedIsland(GenerationWork work, int tag, Func<Vector2, bool> onLand) =>
        PublishStagedIsland(work, tag, onLand, prepared: null);

    /// <inheritdoc cref="PublishStagedIsland(GenerationWork, int, Func{Vector2, bool})"/>
    internal static Exception? PublishStagedIsland(GenerationWork work, int tag, Func<Vector2, bool> onLand, StagedPublishPrep? prepared)
    {
        if (!CrossIslandReads.IsHidden(tag)) return new InvalidOperationException($"island {tag} is not hidden: only an island built out of sight is published so");
        RoadRules rules = work.Rules;
        bool folding = false, joined = false, appended = false, sent = false, applying = false;
        try
        {
#if ROADS_TESTS
            StagedPublishStepForTests?.Invoke("hidden");
#endif
            StagedPublishPrep prep = prepared ?? PrepareStagedPublish(rules, tag);
            HashSet<Vector2s> reach = prep.Reach;
            folding = true;
            RoadSpatialGrid.FoldStaged(tag);
            FoldStagedStarts(tag);
            StairStructures.FoldStaged(tag);
#if ROADS_TESTS
            StagedPublishStepForTests?.Invoke("folding");
#endif
            PlacedLocations.FoldStaged(tag);
            FoldStagedDoors(tag);
            WalkOn.FoldStaged(tag);
            FoldStagedReached(tag);
            FoldStagedEntryStairs(tag);
            FoldStagedCounts(tag);
            CrossIslandReads.Show(tag);
            StairStructures.SortCanonical();
            SortRecordsCanonical();
            StructurePlans.IslandShown(tag, prep.PlannedWorld, prep.BridgePieces, prep.StairPieces);
#if ROADS_TESTS
            StagedPublishStepForTests?.Invoke("shown");
#endif
            appended = RoadSpatialGrid.AppendIsland(tag, reach);
            joined = true;
            m_networkDirty = true;
            work.TakeRouted(tag - 1);
            if (appended) RoadNetworkSync.Publish();
            sent = true;
#if ROADS_TESTS
            StagedPublishStepForTests?.Invoke("joined");
#endif
            applying = true;
            ApplyIslandToLoadedZones(rules);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!joined)
            {
                StagedIslands.Forget(tag, onLand, folding);
                return error;
            }
            // Joined, it stays: its append is the network's version and saved bytes (forgetting it now would make a network
            // that is no append, rebaking every zone, and leave terrain a partial write stamped without its roads). Its zones
            // are owed still: a terrain write is owed by network version (RoadTerrainModifier.WriteAsked), and the bake's append
            // branch queues the island's zones (ServerTerrainBake, RoadSpatialGrid.ZonesChangedSince).
            Log.LogError($"Staged island {tag} was published and kept, but a later step failed (what it skipped is tried once more; the bake writes its terrain): {error}");
            // What the fault skipped is still owed and tried once more, each on its own: the peers' one send, and the loaded
            // zones' terrain and bridges (ApplyIslandToLoadedZones: StructurePlacement.SpawnInLoadedZones, whose zones
            // never spawn again while they stay loaded and which the bake leaves to it). Both lay nothing twice.
            if (!sent) Owed(tag, "the peers' send", RoadNetworkSync.Publish);
            if (!applying) Owed(tag, "the loaded zones", () => ApplyIslandToLoadedZones(rules));
        }
        Log.LogInfo($"Staged island {tag} (id {work.Islands[tag - 1].Island.Id}) published" +
            (appended ? $": road network {RoadSpatialGrid.RoadNetworkVersion}, append {RoadSpatialGrid.AppendCount}" : " with no roads"));
        return null;
    }

    /// <summary>A step of staged island <paramref name="tag"/>'s publish that a fault after it joined skipped (<see cref="PublishStagedIsland"/>),
    /// tried once more; a fault of its own said, never thrown.</summary>
    private static void Owed(int tag, string what, Action step)
    {
        try { step(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.LogError($"Staged island {tag}: {what} failed again after its publish (road_bake writes its terrain; its bridges spawn when those zones load again): {error}");
        }
    }

#if ROADS_TESTS
    /// <summary>Called at each step of a staged island's publish ("hidden", "folding", "shown", "joined") and as one is forgotten
    /// ("forgetting", StagedIslands.Forget): a test's fault there.</summary>
    internal static Action<string>? StagedPublishStepForTests;
    /// <summary>Run on an island's worker as it starts building island <c>number</c> (admitted, its row claimed,
    /// GenerationWork.BuildIsland), and whether it is built in the background: a test holds the island there.</summary>
    internal static Action<int, bool>? IslandBuildsForTests;
    /// <summary>The summary's road and staircase counts: a test that its counts are taken back.</summary>
    internal static (int roads, int stairRuns) SummaryCountsForTests => (m_roadsGeneratedCount, m_stairRuns);
#endif

    /// <summary>Drop the generation's pathfinders and the terrain grid they shared
    /// (<see cref="SharedTerrain"/>): kept, a world's grid held tens of MB for the
    /// rest of the session, read by nothing until the next generation.</summary>
    private static void ReleasePathfinders()
    {
        m_generationRules = null;
        m_generationWorld = null;
        m_pathfinder = null;
        m_threadPathfinders?.Dispose();
        m_threadPathfinders = null;
        s_newThreadFinder = null;
        SharedTerrain.Clear();
    }

    /// <summary>How a worker's search is made (<see cref="ResetGenerationState"/>): its first use on a thread, and again after each island.</summary>
    private static Func<RoadPathfinder>? s_newThreadFinder;

    /// <summary>
    /// Island <paramref name="island"/> (its worker number, CrossIslandReads) is built, on this its worker's thread: what only that
    /// island asks again is let go of now rather than held to the generation's end. What its searches remembered (IslandMemos.End),
    /// and this worker's search, whose own memos are of the island's cells (islands are separate land):
    /// the worker's next island starts with a new one, as its first did (which worker builds which island varies from run to run, so
    /// nothing a search held from one island is read by the next). Its terrain-memo counters are handed to the totals first.
    /// The generation tables' pooled blocks
    /// (GenerationTables.IslandBuilt): freed to the operating system now, a running island's tables renting new ones as they need.
    /// A memory that runs tight is reclaimed for the islands waiting to start (IslandAdmission.ReclaimIfTight), except after a
    /// stop (<paramref name="reclaims"/> false): a blocking collection would only lengthen the stop.
    /// </summary>
    private static void LetGoOfIsland(int island, bool reclaims)
    {
        IslandMemos.End(island);
        RoadStairRuns.LayoutsAhead.IslandBuilt(island);
        StairKeepOut.ForgetIsland(island);
        RoadStairRuns.ForgetThreadGround();
        StairLayout.ForgetThreadScratch();
        BridgeLayout.ForgetThreadChannels();
        GenerationTables.IslandBuilt();
        var finders = m_threadPathfinders;
        if (finders != null && finders.IsValueCreated && finders.Value is RoadPathfinder old)
        {
            old.LetGo();
            finders.Value = null;
        }
        if (reclaims) GenerationMemory.IslandAdmission.Running?.ReclaimIfTight();
    }

    /// <summary>A worker's reusable generation scratch. Registered only when allocated, cleared after every worker drains.</summary>
    internal abstract class GenerationScratch
    {
        private static readonly List<GenerationScratch> s_kept = new();
        internal bool Released { get; private set; }

        // Manual searches and layout threads can end long before the staged queue drains.
        [ThreadStatic] private static List<GenerationScratch>? t_owned;

#if ROADS_TESTS
        /// <summary>Tests: the buffers made and not released.</summary>
        internal static int Held;
#endif

        protected GenerationScratch()
        {
#if ROADS_TESTS
            System.Threading.Interlocked.Increment(ref Held);
#endif
            if (t_owned != null) t_owned.Add(this);
            else lock (s_kept) s_kept.Add(this);
        }

        internal static T ForWorker<T>(Func<T> search)
        {
            List<GenerationScratch>? previous = t_owned;
            var owned = new List<GenerationScratch>();
            t_owned = owned;
            try { return search(); }
            finally
            {
                t_owned = previous;
                Release(owned);
            }
        }

        internal abstract void Clear();

        /// <summary>Folds any thread-local counters buffered on this scratch into their shared totals.</summary>
        internal virtual void FlushCounters() { }

        internal static void FlushAllCounters()
        {
            lock (s_kept)
                foreach (GenerationScratch scratch in s_kept)
                    scratch.FlushCounters();
        }

        internal static void ReleaseAll()
        {
            lock (s_kept) Release(s_kept);
        }

        /// <summary>This worker (<see cref="ForWorker{T}"/>) has nothing to do for now: its buffers go, and are made again as its
        /// next work asks for them.</summary>
        internal static void ReleaseMine()
        {
            if (t_owned != null) Release(t_owned);
        }

        private static void Release(List<GenerationScratch> buffers)
        {
            foreach (GenerationScratch scratch in buffers)
            {
                scratch.FlushCounters();
                scratch.Clear();
                scratch.Released = true;
#if ROADS_TESTS
                System.Threading.Interlocked.Decrement(ref Held);
#endif
            }
            buffers.Clear();
        }
    }

    /// <summary>A run's end, on the main thread: the game's lookups opened again (the seal, LocationLevelling.Unseal), and the
    /// workers' prepared session let go of (<see cref="ReleaseWorkerSnapshot"/>) unless a staged queue holds it for the islands
    /// its run left for later (StagedIslands.Take), which lets go of it once (StagedIslands.Release).</summary>
    internal static void ReleaseGenerationResources()
    {
        LocationLevelling.Unseal();
        if (!StagedIslands.Holds) ReleaseWorkerSnapshot();
    }

    /// <summary>What a run's workers read and nothing else does: its world, record and searches with the terrain they share,
    /// its locations not placed, its scratch, the junction fills as committed (read by the islands' stitches alone). Let go of once, at the run's end or at its staged queue's
    /// (<see cref="ReleaseGenerationResources"/>).</summary>
    internal static void ReleaseWorkerSnapshot()
    {
        PlacedLocations.ForgetNotPlaced();
        ReleasePathfinders();
        RoadStairRuns.ClearPlanningGround();
        RoadJunctionFillet.Reset();
        GenerationScratch.ReleaseAll();
        s_worldGround = null;
        m_generationWorld = null;
        m_generationRules = null;
    }

    /// <summary>The running generation's record, from its preparation to its end: the destinations' eligibility and selection
    /// (the .cfg's fields) read it on every thread, and an island's preparation reads it before the old network's searches go.</summary>
    private static RoadRules? m_generationRules;
    private static RoadRules GenerationRules(RoadRules rules) => m_generationRules ?? rules;
    private static WorldGenerator? m_generationWorld;
    // As WorldGenerator.instance was read before: callers that can run without a world check it.
    internal static WorldGenerator GenerationWorld => m_generationWorld ?? WorldGenerator.instance!;

    #region Core Road Generation Primitive

    /// <summary>How many roads were dropped because no profile inside the
    /// grade cap joins their two ends. Counted so the cost of the cap is a
    /// number in the generation summary rather than a matter of opinion.</summary>
    private static int m_roadsRefusedForGrade;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> m_refusalReasons = new();
    /// <summary>Destinations chosen, and destinations that ended up with a
    /// road. These are per DESTINATION; the refusal counters below are per
    /// ATTEMPT, and a destination is offered several candidates before it is
    /// given up on, so the two do not add up to each other.</summary>
    private static int m_destinationsSelected;
    private static int m_destinationsConnected;
    /// <summary>Destinations given no road as they were not placed before their roads (<see cref="PlacedLocations.NotPlaced"/>):
    /// counted among those chosen and not reached.</summary>
    private static int m_destinationsNotPlaced;

    /// <summary>How many roads found no route at all. With a grade cap on,
    /// most of these are a destination the cap put out of reach rather than
    /// one across water, so the two are counted apart.</summary>
    private static int m_roadsWithNoRoute;

    /// <summary>What each island worker added to the summary counters (<see cref="m_roadsGeneratedCount"/>,
    /// <see cref="m_roadsRefusedForGrade"/>, <see cref="m_roadsWithNoRoute"/>, <see cref="m_refusalReasons"/>), by its number
    /// (<see cref="CrossIslandReads.Me"/>), so a failed island's are taken back with its roads (<see cref="TakeBackCounts"/>); and so
    /// the debug summary's tallies of what it laid (<see cref="m_stairRuns"/>, <see cref="m_viaductsLaid"/>, <see cref="m_deckFlights"/>,
    /// <see cref="m_bridgeDeckFlights"/>): a failed island's staircases, viaducts and flights are left out with its roads. Its
    /// destinations (<see cref="m_destinationsSelected"/>, <see cref="m_destinationsConnected"/>, <see cref="m_destinationsNotPlaced"/>)
    /// and arrivals off level (<see cref="m_reachedOffLevel"/>, <see cref="m_behindRidge"/>) stay counted as chosen. The worker
    /// of an island hidden while it builds (CrossIslandReads.Hide) counts into its tally alone (<see cref="CountsShown"/>): the
    /// summary's counters take all of it at its show (<see cref="FoldStagedCounts"/>) and none of it when it is forgotten.</summary>
    private sealed class IslandTally
    {
        internal int Roads, RefusedForGrade, NoRoute;
        internal int StairRuns, ViaductsLaid, DeckFlights, BridgeDeckFlights;
        internal int Selected, Connected, NotPlaced, ReachedOffLevel, BehindRidge;
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Reasons = new();
        /// <summary>Its counts in one fixed order (<see cref="CountFields"/> of them), for its checkpoint (WriteIslandRecords).</summary>
        internal int[] Counts
        {
            get => new[] { Roads, RefusedForGrade, NoRoute, StairRuns, ViaductsLaid, DeckFlights, BridgeDeckFlights, Selected, Connected, NotPlaced, ReachedOffLevel, BehindRidge };
            set
            {
                (Roads, RefusedForGrade, NoRoute, StairRuns, ViaductsLaid, DeckFlights) = (value[0], value[1], value[2], value[3], value[4], value[5]);
                (BridgeDeckFlights, Selected, Connected, NotPlaced, ReachedOffLevel, BehindRidge) = (value[6], value[7], value[8], value[9], value[10], value[11]);
            }
        }
        internal const int CountFields = 12;
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, IslandTally> s_islandTallies = new();
    private static IslandTally? Tally => CrossIslandReads.Me is int me && me > 0 && me != CrossIslandReads.Kept ? s_islandTallies.GetOrAdd(me, _ => new IslandTally()) : null;

    /// <summary>Whether a count on this thread reaches the summary's counters now: everywhere but on the worker of an island
    /// hidden while it builds, whose counts wait in its tally (<see cref="FoldStagedCounts"/>).</summary>
    private static bool CountsShown => !CrossIslandReads.IsHidden(CrossIslandReads.Tag);


    /// <summary>A road refused when built, for <paramref name="why"/> (<see cref="m_refusalReasons"/>), or only counted as
    /// refused (<see cref="m_roadsRefusedForGrade"/>) without one: the one count of a refusal, an island worker's tallied.</summary>
    private static void CountRefusal(string? why)
    {
        if (why != null) CountReason(why);
        if (CountsShown) System.Threading.Interlocked.Increment(ref m_roadsRefusedForGrade);
        if (Tally is IslandTally t) System.Threading.Interlocked.Increment(ref t.RefusedForGrade);
    }

    /// <summary>A refusal's reason counted (<see cref="m_refusalReasons"/>), an island worker's tallied.</summary>
    private static void CountReason(string why)
    {
        if (CountsShown) m_refusalReasons.AddOrUpdate(why, 1, (_, n) => n + 1);
        Tally?.Reasons.AddOrUpdate(why, 1, (_, n) => n + 1);
    }

    /// <summary>A road that found no route (<see cref="m_roadsWithNoRoute"/>), an island worker's tallied.</summary>
    private static void CountNoRoute()
    {
        if (CountsShown) System.Threading.Interlocked.Increment(ref m_roadsWithNoRoute);
        if (Tally is IslandTally t) System.Threading.Interlocked.Increment(ref t.NoRoute);
    }

    /// <summary>A failed island's counts taken back from the summary's (<see cref="LeaveOutFailedIslands"/>): its roads are
    /// left out, so the summary counts the roads and refusals of the islands published. An island still hidden
    /// (<see cref="ForgetStagedIsland"/>) gave the summary nothing: its tally goes, nothing is taken back. Main thread, every
    /// worker stopped.</summary>
    private static void TakeBackCounts(int island)
    {
        if (!s_islandTallies.TryRemove(island, out IslandTally? t) || CrossIslandReads.IsHidden(island)) return;
        lock (m_recordGate) { m_roadsGeneratedCount -= t.Roads; s_roadNumbers -= t.Roads; }
        System.Threading.Interlocked.Add(ref m_roadsRefusedForGrade, -t.RefusedForGrade);
        System.Threading.Interlocked.Add(ref m_roadsWithNoRoute, -t.NoRoute);
        System.Threading.Interlocked.Add(ref m_stairRuns, -t.StairRuns);
        System.Threading.Interlocked.Add(ref m_viaductsLaid, -t.ViaductsLaid);
        System.Threading.Interlocked.Add(ref m_deckFlights, -t.DeckFlights);
        System.Threading.Interlocked.Add(ref m_bridgeDeckFlights, -t.BridgeDeckFlights);
        foreach (var reason in t.Reasons)
            if (m_refusalReasons.AddOrUpdate(reason.Key, 0, (_, had) => had - reason.Value) <= 0) m_refusalReasons.TryRemove(reason.Key, out _);
    }

    /// <summary>A hidden island's counts join the summary's at its show (<see cref="CountsShown"/>): all it counted, once; its
    /// tally kept, as a shown island's is, so a publish failing after it takes them back (<see cref="TakeBackCounts"/>).
    /// Main thread, its worker drained, before CrossIslandReads.Show.</summary>
    internal static void FoldStagedCounts(int tag)
    {
        if (!CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not hidden: its counts reached the summary as it counted them");
        if (!s_islandTallies.TryGetValue(tag, out IslandTally? t)) return;
        lock (m_recordGate) m_roadsGeneratedCount += t.Roads;
        System.Threading.Interlocked.Add(ref m_roadsRefusedForGrade, t.RefusedForGrade);
        System.Threading.Interlocked.Add(ref m_roadsWithNoRoute, t.NoRoute);
        System.Threading.Interlocked.Add(ref m_stairRuns, t.StairRuns);
        System.Threading.Interlocked.Add(ref m_viaductsLaid, t.ViaductsLaid);
        System.Threading.Interlocked.Add(ref m_deckFlights, t.DeckFlights);
        System.Threading.Interlocked.Add(ref m_bridgeDeckFlights, t.BridgeDeckFlights);
        System.Threading.Interlocked.Add(ref m_destinationsSelected, t.Selected);
        System.Threading.Interlocked.Add(ref m_destinationsConnected, t.Connected);
        System.Threading.Interlocked.Add(ref m_destinationsNotPlaced, t.NotPlaced);
        System.Threading.Interlocked.Add(ref m_reachedOffLevel, t.ReachedOffLevel);
        System.Threading.Interlocked.Add(ref m_behindRidge, t.BehindRidge);
        foreach (var reason in t.Reasons) m_refusalReasons.AddOrUpdate(reason.Key, reason.Value, (_, had) => had + reason.Value);
    }

    /// <summary>PROCEDURALROADS_ROADS_LOG: say where each road was refused for crossing or running beside
    /// another, and list every destination left unconnected with how its last road attempt failed.
    /// Off by default: off, nothing is noted or logged.</summary>
    internal static readonly bool RoadsLog = DebugSwitches.Flag("ROADS_LOG", false);
    /// <summary>Per location (its identity, LocationKey), with <see cref="RoadsLog"/>: how its last road attempt failed,
    /// and whether a road was built to it.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), string> m_lastFailure = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), bool> m_builtTo = new();
    /// <summary>A location's key in every per-location store (here, RoadDoors' and PlacedLocations'): its identity, the centre it is
    /// carried by, exactly (as RoadLocationProtection.Footprint.Is compares it; never rounded, so two locations a metre apart keep
    /// their own entries). The one owner of a location's identity as a key (docs/OWNERS.md).</summary>
    internal static (float, float) LocationKey(Vector2 c) => (c.x, c.y);
    private static void NoteFailure(Vector2 a, Vector2 b, string why, Vector2? at = null, bool ranOut = false)
    {
        t_capture?.Refused(why, at, ranOut);
        if (!RoadsLog) return;
        m_lastFailure[LocationKey(a)] = why;
        m_lastFailure[LocationKey(b)] = why;
    }
    private static void NoteBuilt(Vector2 a, Vector2 b)
    {
        if (!RoadsLog) return;
        m_builtTo[LocationKey(a)] = true;
        m_builtTo[LocationKey(b)] = true;
    }

    /// <summary>Per location (its identity, LocationKey), with <see cref="RoadsLog"/>: the staircase that failed where a road to it gave
    /// up its stairs.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), string> m_stairsFailed = new();
    /// <summary>With <see cref="RoadsLog"/>: why roads were searched as a plain road, and how often.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> m_stairFallbacks = new();
    /// <summary>With <see cref="RoadsLog"/>: road ends at a location, by what became of an approach staircase there.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> m_locationApproaches = new();
    /// <summary>With <see cref="RoadsLog"/>: the generation's staircase tallies for the summary.</summary>
    private static int m_stairRuns, m_stairRoadsUnlaid, m_stretchRetries, m_stretchRetriesKept, m_tightTurnStairs, m_tightTurnStairsBuilt, m_notLevelEnds;
    /// <summary>With <see cref="RoadsLog"/>: road ends kept close to their location, within <see cref="ReachRise"/> of its level
    /// but more than <see cref="StairLayout.StairFitsFrom"/> off (<see cref="EndNotLevel"/>), or short of a placed location's landing
    /// (<see cref="PlanEntry"/>), with no staircase onto it.</summary>
    private static int m_closeEnds;
    /// <summary>Staircases laid by this thread, with <see cref="RoadsLog"/>: a retry reads it to know whether it kept the road's stairs.</summary>
    [System.ThreadStatic] private static int t_stairRunsLaidHere;

    private static void ClearStairNotes()
    {
        m_stairsFailed.Clear();
        m_stairFallbacks.Clear();
        m_locationApproaches.Clear();
        m_stairRuns = m_stairRoadsUnlaid = m_stretchRetries = m_stretchRetriesKept = m_tightTurnStairs = m_tightTurnStairsBuilt = 0;
        m_stairsAddedPlanning = m_stairsAddedPlanningSaved = m_stairsAddedCommit = m_stairsAddedCommitSaved = 0;
        m_sunkFeetDropped = m_sunkFeetDroppedSaved = 0;
        m_notLevelEnds = m_closeEnds = 0;
    }

    /// <summary>The summary's staircase lines, with <see cref="RoadsLog"/>.</summary>
    internal static void LogStairs()
    {
        static string ByCount(IEnumerable<KeyValuePair<string, int>> tally) =>
            string.Join("; ", tally.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {kv.Key}"));
        Log.LogDebug($"  Staircases: {m_stairRuns} laid on roads; {m_stretchRetries} search(es) again with a staircase's stretch closed, " +
                    $"{m_stretchRetriesKept} of them built with stairs; " +
                    $"{m_tightTurnStairs} search(es) again with stairs open at switchback turns too close to fit, {m_tightTurnStairsBuilt} of them built with stairs; " +
                    $"{m_notLevelEnds} road(s) refused for an end not level with its location ({ReachRise:F1} m) and no approach staircase onto it; " +
                    $"{m_closeEnds} end(s) kept close to their location, within {ReachRise:F1} m of its level or short of its landing, with no approach staircase; " +
                    $"{RoadStairRuns.FeetStartedLower} started further back down their road; {RoadStairRuns.KitsRelaid} stretch(es) laid again in the kit their staircase stood in; " +
                    $"{RoadStairRuns.RidgeTopsRoaded} lay(s) again with a ridge crossed by road over its top; " +
                    $"{RoadStairRuns.RidgesToFeet} start(s) onto a location's landing refused over a ridge or trench to the foot; " +
                    $"{RoadStairRuns.ApproachesNotFacingIn} approach(es) laid not facing into their location ({RoadStairRuns.ApproachFacingReruns} searched again not facing in); " +
                    $"{RoadStairRuns.AimsBuried} aim(s) whose first stair facing in was buried, {RoadStairRuns.LaidBesideTheirAim} approach(es) laid beside such an aim along the lip; " +
                    $"{RoadStairRuns.Crests} top(s) crested onto a lip; {m_humpsLevelled} crest pair(s) planned as road across their hump (built or not); {m_loneFlightsAsRoad} lone short flight(s) planned as road on earthwork (built or not); {m_stairRoadsUnlaid} road(s) searched as a plain road after closing stretches to stairs" +
                    (m_stairFallbacks.IsEmpty ? "" : ": " + ByCount(m_stairFallbacks)));
        if (!m_locationApproaches.IsEmpty)
            Log.LogDebug("  Location approach staircases, by road end at a location: " + ByCount(m_locationApproaches));
        if (!RoadStairRuns.Rejections.IsEmpty)
            Log.LogDebug("  Staircase layouts, by what became of them: " + ByCount(RoadStairRuns.Rejections));
        // Log only (count first): the tops a mirror of the foot's first-flight rule would change (StairLayout.TopLastFlightCount).
        foreach (string line in StairLayout.TopLastFlightCount(StairStructures.Runs)) Log.LogDebug("  " + line);
        if (!RoadStairRuns.LayFailures.IsEmpty)
            Log.LogDebug("  Roads that gave up their stairs, by the staircase that stopped them: " + ByCount(RoadStairRuns.LayFailures));
    }

    /// <summary>What the terrain memo did over a whole generation: how often a
    /// fact was already held, how often the world had to be asked, and how
    /// often a slot was evicted by a different position. Evictions are the
    /// figure that says the memo is too small for the way it is being asked,
    /// which a hit rate on its own does not.</summary>
    private static void LogTerrainMemoCounters()
    {
        if (m_threadPathfinders != null)
            foreach (var finder in m_threadPathfinders.Values) finder?.FoldTerrainMemoCounters();
        long hits = RoadTerrainSamples.TotalHits, misses = RoadTerrainSamples.TotalMisses;
        long asked = hits + misses;
        if (asked == 0) return;
        Log.LogDebug($"Terrain memo: {asked} fact(s) asked, {hits} held ({100.0 * hits / asked:F1}%), " +
                     $"{misses} read from the world ({RoadTerrainSamples.TotalTerrainCalls} generator call(s)), " +
                     $"{RoadTerrainSamples.TotalReplacements} slot(s) evicted.");
        if (!SearchStats.Enabled) return;
        // Info, beside the search times it is part of: in game the generator's share
        // of a search (its river cache takes a write lock on every miss) can only be
        // read here; offline it is a dump lookup and says nothing.
        double seconds = RoadTerrainSamples.TotalTerrainTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        long calls = RoadTerrainSamples.TotalTerrainCalls;
        Log.LogInfo(FormattableString.Invariant($"  World generator behind the search memo: {seconds:F0} s summed over threads, ") +
                    FormattableString.Invariant($"{calls} call(s), {(calls > 0 ? seconds * 1e6 / calls : 0):F1} us each"));
    }

    internal static float? LocationGround(Vector2 endPoint, Vector2 center, float radius)
    {
        if (radius <= 0f || GenerationWorld == null)
            return null;
        IReadOnlyList<LevelOp>? ops = LocationLevelling.OpsAt(center);
        if (ops == null)
            return null;
        float centreGround = LocationLevelling.CentreHeight(center, GenerationWorld);
        float? levelled = PlacedLocations.ExpectedLevelAt(endPoint, center, centreGround, ops, GenerationWorld);
        if (!levelled.HasValue)
            return null;
        return RoadWater.BuiltDry(levelled.Value) ? levelled : null;
    }

    /// <summary>The road's approach to the location at <paramref name="centre"/> improved (RoadLocationApproach.Improve), its
    /// candidates offered to <paramref name="builds"/> (PlanFromPath: the whole road with each, as PlanCandidate builds it).
    /// Unknown location shaping keeps the road's own approach, which goes on to the same planning.</summary>
    internal static List<Vector2> ImproveLocationApproach(List<Vector2> path, Vector2 centre,
        float radius, float width, bool atStart, RoadRules rules, Func<List<Vector2>, bool>? builds = null)
    {
        var world = GenerationWorld;
        if (world == null || radius <= 0f) return path;
        var ops = LocationLevelling.OpsAt(centre);
        // Copy the terrain facts once: scoring must not reload the template
        // for every vertex. Unknown location shaping keeps the road's own approach.
        if (!LocationLevelling.Levels(ops)) return path;
        float centreHeight = LocationLevelling.CentreHeight(centre, world);
        float? platform = LocationLevelling.ApproachHeight(centreHeight, ops);
        if (platform is float level && !RoadWater.BuiltDry(level)) platform = null;
        Log.LogDebug($"Location approach {centre}: keep-out edge {radius:F1}m, approach {(platform.HasValue ? platform.Value.ToString("F2") : "unknown")}m");
        Func<float, float, float> expected = PlacedLocations.ExpectedGround(centre, centreHeight, ops, world);
        float Ground(Vector2 p) => expected(p.x, p.y);
        float? Target(Vector2 p) => platform.HasValue && FloatBits.Abs(Ground(p) - platform.Value) <= StairLayout.StairFitsFrom
            ? Ground(p) : PlacedLocations.ExpectedLevelAt(p, centre, centreHeight, ops, world);
        return RoadLocationApproach.Improve(path, centre, radius, width, world, rules, atStart, Target, Ground, platform, builds);
    }

    internal static float? ApproachGround(Vector2 point, Vector2 centre, float radius)
    {
        float? local = LocationGround(point, centre, radius);
        if (local.HasValue || radius <= 0f || GenerationWorld == null) return local;
        var world = GenerationWorld;
        float centreHeight = LocationLevelling.CentreHeight(centre, world);
        float? platform = LocationLevelling.ApproachHeight(centreHeight, LocationLevelling.OpsAt(centre));
        // The ground before roads, the one ground every pre-road judge reads (a placed-first Location's levelled ground in its
        // footprint, else the natural ground).
        float ground = GroundBeforeRoads(point.x, point.y, world);
        // Never make an arbitrary high embankment merely to hit a platform.
        // The approach search must first find naturally nearby elevation.
        if (platform.HasValue)
            return RoadWater.BuiltDry(platform.Value) && FloatBits.Abs(ground - platform.Value) <= StairLayout.StairFitsFrom ? ground : null;
        // A location with no flat (a cabin that only smooths round its centre, not placed first or placed with no landing to go
        // onto: PlacedLocations.Prepare) is arrived at its ground at its edge on the road's side (ArrivalHeight). An end whose
        // ground is level with that, as the reached test has it (ReachRise), is held there and so ends on the level landing
        // every location's end gets (RoadSpatialGrid.LocationEnds), at a road's start as at its end; from there it is carried on
        // level to the edge (CarryOnToEdges). No higher bank or deeper cut than the reached test allows. The edge is the
        // location's own (its footprint's arrival radius): the radius asked here is the road's ring, outside it.
        float arrival = RoadLocationProtection.ArrivalRadiusAt(centre, 0f);
        if (arrival > 0f && !PlacedLocations.TryGetReady(centre, out _) && ArrivalHeight(centre, arrival, point) is float edge
            && RoadWater.BuiltDry(edge) && FloatBits.Abs(ground - edge) <= ReachRise)
            return edge;
        return null;
    }

    /// <summary>
    /// Core primitive: Generates a single road between two points.
    /// Handles pathfinding, radius trimming, and adding to the spatial grid.
    /// </summary>
    /// <param name="startCenter">Center of the start location</param>
    /// <param name="startRadius">Exterior radius of start location (road starts at edge)</param>
    /// <param name="endCenter">Center of the end location</param>
    /// <param name="endRadius">Exterior radius of end location (road ends at edge)</param>
    /// <param name="width">Width of the road</param>
    /// <param name="label">Optional label for logging</param>
    /// <returns>True if road was successfully generated</returns>
    public static bool GenerateRoad(
        Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius,
        float width, RoadRules rules, string? label = null) =>
        GenerateRoad(startCenter, startRadius, endCenter, endRadius, width, label, null, rules);

    /// <summary>How many stretches whose staircase could not be laid a road closes to stairs, one at a time,
    /// searched again after each with stairs open everywhere else, before it is searched once as a plain road, so one
    /// stretch that will not lay does not cost the whole road its other staircases.</summary>
    public const int StairStretchRetries = 3;
    /// <summary>Cells round a failed stretch also closed, so the search does not lay the same
    /// staircase one column over.</summary>
    internal const int StairStretchReachCells = 1;
    /// <summary>Cells round switchback turns too close to fit their curves opened to stairs when the
    /// road is searched again (<see cref="RoadPathfinder.OpenToStairs"/>).</summary>
    internal const int TightTurnStairReachCells = 3;
#if ROADS_TESTS
    /// <summary>The meetings with the network asked on this thread (MeetingRefusal): a test's count.</summary>
    [System.ThreadStatic] internal static int t_meetingsAsked;
    internal static Action? BeforeRoadStorage;
    /// <summary>Tests: called halfway through storing a road (its points and line stored, its crossings, given, and start not
    /// yet). A fault here is past the road's own handler: it ends the island (LeaveOutFailedIslands).</summary>
    internal static Action<List<RoadCrossing>>? WhileStoringRoad;
    /// <summary>Tests: called once a road is all stored (its crossings and start too), still in the island's run: a fault here
    /// ends the island as <see cref="WhileStoringRoad"/>'s does.</summary>
    internal static Action? AfterStoringRoad;
    /// <summary>Tests: a refusal the one list (RoadRefusal) gives before its own, for a road as it would be committed.</summary>
    internal static Func<PlannedRoad, Refusal?>? RefusedFirst;
    internal static Action<RoadPathfinder>? AfterEarthworkPenalty;
    /// <summary>Generation's road as its final check read it, just before it is stored (a test's hook).</summary>
    internal static Action<WrittenRoad>? RoadChecked;
#endif
    [System.ThreadStatic] private static bool t_inRoad;
    // Once shared geometry may have changed, a failure must reach the generation owner.
    [System.ThreadStatic] private static bool t_storingRoad;
    internal const string PlanningExceptionRefusal = "planning exception";

    /// <param name="joinedThrough">Where the end is a junction a join search chose (<see cref="JoinTo"/>), the network cell that
    /// search arrived at it through: every search for this road, and each of its searches again, arrives there as that
    /// search judged (RoadPathfinder.ArrivesLevel). None for every other end.</param>
    /// <param name="fromNetwork">True when <paramref name="startCenter"/> is itself a junction on an existing road (a component
    /// stitch): keeps the exact start point on the network and allows the symmetric departure margin in
    /// <see cref="PassesTheNetwork"/>.</param>
    /// <param name="iterationLimit">Optional search iteration cap for this road's searches and re-routes.</param>
    internal static bool GenerateRoad(
        Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius,
        float width, string? label, List<Vector2>? networkHints, RoadRules rules, Vector2? joinedThrough = null,
        bool fromNetwork = false, int? iterationLimit = null)
    {
        Vector2? priorJoiningFrom = t_joiningFrom;
        t_joiningFrom = fromNetwork ? startCenter : null;
        try
        {
        // The cells a retry closes to stairs belong to this road alone.
        if (t_inRoad || Finder == null)
            return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, default, rules, fromNetwork, iterationLimit);
        t_inRoad = true;
        t_storingRoad = false;
        RoadStairRuns.LayoutsAhead.RoadBegins();
        int rests = RoadPitches.RestsRefusals;
        bool builtRoad = false;
        if (!RoadPitches.LastResort) RoadPitches.ForgetLastResort();
        t_bandedEnds?.Clear();
        t_refusedAt = null;
        t_reEnd = null;
        try
        {
            bool built = t_reverseJoin != null
                ? GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, default, rules, fromNetwork, iterationLimit)
                : GenerateRoadByDoors(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, rules, fromNetwork, iterationLimit);
            // A second road at a Location already served: on the same side as a way in there (ReEndOnAWayIn), kept at its ring
            // beside the road serving it (KeptAtItsRingBesideItsRoad), or joining one straight away (PlanStop.Duplicate). A whole
            // duplicate (DuplicateWhole: its other end reached too) is dropped: not built, and nothing replaces it (the
            // Location is reached already, so nothing is lost).
            if (!built && t_reEnd is var (location, wayIn, whole, kind))
            {
                t_reEnd = null;
                string how = kind == DuplicateKind.SameSide ? " on the same side" : kind is DuplicateKind.KeptAtItsRing or DuplicateKind.KeptAtItsRingFarther ? ", kept at its ring" : "";
                if (whole)
                {
                    if (kind == DuplicateKind.SameSide) System.Threading.Interlocked.Increment(ref m_sameSideDropped);
                    else if (kind == DuplicateKind.KeptAtItsRing) System.Threading.Interlocked.Increment(ref m_ringKeptDropped);
                    else System.Threading.Interlocked.Increment(ref m_joiningDropped);
                    if (label != null) Log.LogDebug(FormattableString.Invariant(
                        $"Road {label}: a second road at the location at ({location.x:F1}, {location.y:F1}), duplicating its way in at ({wayIn.x:F1}, {wayIn.y:F1}){how}: dropped"));
                    return builtRoad = false;
                }
                // Its other end not reached: only its stretch at the location is a duplicate, and only
                // that part is dropped. The road to its other end is searched once more from that way's road, as a junction (radius
                // 0, as a location's join to the network ends, JoinLocation), never from the location.
                // As clean as the first search began: no banded ends nor refusal places carried over from it.
                t_bandedEnds?.Clear();
                t_refusedAt = null;
                bool atStart = NearerItsStart(location, startCenter, endCenter);
                Finder?.ClearNoStairs();
                t_doors = null;
                t_keepsItsOwnWayIn = true;
                built = atStart
                    ? GenerateRoadByDoors(wayIn, 0f, endCenter, endRadius, width, label, networkHints, joinedThrough, rules, fromNetwork, iterationLimit)
                    : GenerateRoadByDoors(startCenter, startRadius, wayIn, 0f, width, label, networkHints, null, rules, fromNetwork, iterationLimit);
                bool farther = kind == DuplicateKind.KeptAtItsRingFarther;
                if (farther) System.Threading.Interlocked.Increment(ref built ? ref m_ringFartherFromItsRoad : ref m_ringFartherKept);
                else
                {
                    bool ring = kind == DuplicateKind.KeptAtItsRing;
                    if (built) System.Threading.Interlocked.Increment(ref ring ? ref m_ringKeptFromItsRoad : ref m_sameSideFromItsRoad);
                    else System.Threading.Interlocked.Increment(ref ring ? ref m_ringKeptFromItsRoadRefused : ref m_sameSideFromItsRoadRefused);
                }
                if (label != null) Log.LogDebug(FormattableString.Invariant(
                    $"Road {label}: its stretch at the location at ({location.x:F1}, {location.y:F1}) duplicates its way in{how}; searched again from that way's road at ({wayIn.x:F1}, {wayIn.y:F1}): {(built ? "built" : "refused (" + RoadSpatialGrid.LastRefusal + ")")}{(farther && !built ? "; it keeps its own way in" : "")}"));
                if (built || !farther) return builtRoad = built;
                // Kept at its ring meeting the serving road farther than straight away, refused from that road: the road keeps
                // its own way in (a duplicate is kept where the roads cannot be joined otherwise), searched once more as it was first, and on as any road from there.
                t_bandedEnds?.Clear();
                t_refusedAt = null;
                Finder?.ClearNoStairs();
                t_doors = null;
                built = t_reverseJoin != null
                    ? GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, default, rules, fromNetwork, iterationLimit)
                    : GenerateRoadByDoors(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, rules, fromNetwork, iterationLimit);
                t_reEnd = null;
            }
            if (built || t_bandedEnds == null || t_bandedEnds.Count == 0) return builtRoad = built;
            // A road ending at a custom location's MWL stand-off (OffLevelStandOff) refused in its planning (the earthwork
            // cap, the grade cap) on the stretch the grade's stand-off gives up, or where the refusal does not say:
            // searched once more ending at the grade's stand-off. Refused anywhere else, the search again is the same refusal.
            if (!RefusedAtABandedEnd(t_refusedAt, t_bandedEnds))
            {
                if (label != null) Log.LogDebug($"Road {label}: refused ending at the MWL stand-off ({RoadSpatialGrid.LastRefusal}) away from that end; not searched again");
                return false;
            }
            if (label != null) Log.LogDebug($"Road {label}: refused ending at the MWL stand-off ({RoadSpatialGrid.LastRefusal}); searched again at the grade's stand-off");
            t_noStandOffBand = true;
            Finder?.ClearNoStairs();
            t_doors = null;
            return builtRoad = t_reverseJoin != null
                ? GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, default, rules, fromNetwork, iterationLimit)
                : GenerateRoadByDoors(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, rules, fromNetwork, iterationLimit);
        }
        catch (Exception error) when (!t_storingRoad && t_capture == null && error is not OperationCanceledException)
        {
            RoadLifecycleManager.ThrowIfCancellationRequested();
            RoadSpatialGrid.LastRefusal = PlanningExceptionRefusal;
            RoadSpatialGrid.RefusedAt = null;
            CountRefusal(PlanningExceptionRefusal);
            NoteFailure(startCenter, endCenter, "refused: " + PlanningExceptionRefusal);
            Log.LogWarning($"Road {label ?? "(unlabelled)"} ({startCenter} -> {endCenter}) refused after a planning exception: {error}");
            return false;
        }
        finally
        {
            Finder?.EndRoad(); t_storingRoad = false; t_inRoad = false; t_doors = null; t_noStandOffBand = false; t_bandedEnds?.Clear(); t_refusedAt = null; t_reEnd = null; t_keepsItsOwnWayIn = false;
            // Refused with a climb too steep for its rests among its plans: its locations may be tried as the last resort
            // (RouteIsland's last round).
            if (!builtRoad && !RoadPitches.LastResort && RoadPitches.RestsRefusals > rests && t_restsRefusedEnds is { } ends)
            {
                if (startRadius > 0f) ends.Add(LocationKey(startCenter));
                if (endRadius > 0f) ends.Add(LocationKey(endCenter));
            }
        }
        }
        finally { t_joiningFrom = priorJoiningFrom; }
    }

    /// <summary>The locations of this island worker's roads refused, outside the last resort, with a climb too steep for its
    /// rests among their plans (GenerateRoad): the ones its last round tries (RouteIsland). Null off an island worker.</summary>
    [System.ThreadStatic] internal static HashSet<(float, float)>? t_restsRefusedEnds;

    /// <summary>
    /// Where a road to the location at <paramref name="centre"/> (exterior <paramref name="radius"/>) stops, from its
    /// centre: the one owner for the trim (<see cref="TrimPathToRadii"/>) and for whether the network reaches the
    /// location (<see cref="Reached"/>). Enough room for the road's whole terrain blend outside the
    /// ground the location shapes (<see cref="RoadLocationProtection.ArrivalRadiusAt"/>): over ground the location only
    /// paints the road is carried on, stored into the location so it levels and paints there only along
    /// itself (<see cref="RoadSpatialGrid.Commit"/>). A location placed first keeps its whole footprint: its road is
    /// carried on onto its landing by its own owner (<see cref="PlanEntry"/>). A location not on the preload list
    /// (<see cref="RoadLocationProtection.Enterable"/>) keeps its whole footprint too: its road stops at its edge.
    /// The one owner of A location's ring, doors and keep-out edge (docs/OWNERS.md).
    /// </summary>
    internal static float KeepOutEdge(Vector2 centre, float radius, float width) =>
        KeepOutEdge(centre, radius, width, PlacedLocations.TryGetReady(centre, out _));

    /// <summary><see cref="KeepOutEdge(Vector2, float, float)"/> for a location known to be placed first or not (the
    /// preparation that is making it ready asks before it is).</summary>
    internal static float KeepOutEdge(Vector2 centre, float radius, float width, bool placed) =>
        (placed || !RoadLocationProtection.Enterable(centre) ? RoadLocationProtection.RadiusAt(centre, radius) : RoadLocationProtection.ArrivalRadiusAt(centre, radius))
        + RoadLocationProtection.Clearance(width);

    /// <summary>A road's searches again, each against its own budget: closing a stretch to stairs (StairStretchRetries), the
    /// one tight-turn search with stairs opened, and banning a crossing (CrossingRetries). One spent never spends another.</summary>
    internal readonly struct RoadRetries
    {
        public readonly int StairStretches;
        public readonly bool TightTurn;
        public readonly int CrossingBans;
        /// <summary>Sites searched again on the grid's headings after a knight's crossing there had an end not met
        /// (RoadPathfinder.KeepToGridHeadingsAt), each before the failure counts as a crossing ban: at most CrossingRetries.</summary>
        public readonly int GridFallbacks;
        /// <summary>The route the search found before the last crossing was banned: a search that finds it again took no
        /// notice of the ban, and is not searched again.</summary>
        public readonly IReadOnlyList<Vector2>? BeforeBan;
        private RoadRetries(int stairStretches, bool tightTurn, int crossingBans, IReadOnlyList<Vector2>? beforeBan, int gridFallbacks = 0)
        { StairStretches = stairStretches; TightTurn = tightTurn; CrossingBans = crossingBans; BeforeBan = beforeBan; GridFallbacks = gridFallbacks; }
        public RoadRetries NextStairStretch() => new(StairStretches + 1, TightTurn, CrossingBans, BeforeBan, GridFallbacks);
        public RoadRetries WithTightTurn() => new(StairStretches, true, CrossingBans, BeforeBan, GridFallbacks);
        public RoadRetries NextCrossingBan(IReadOnlyList<Vector2> searched) => new(StairStretches, TightTurn, CrossingBans + 1, searched, GridFallbacks);
        public RoadRetries NextGridFallback(IReadOnlyList<Vector2> searched) => new(StairStretches, TightTurn, CrossingBans, searched, GridFallbacks + 1);
        /// <summary>Whether <paramref name="searched"/> is the route found before the last ban.</summary>
        public bool SameAsBeforeBan(IReadOnlyList<Vector2> searched)
        {
            if (BeforeBan == null || BeforeBan.Count != searched.Count) return false;
            for (int i = 0; i < searched.Count; i++)
                if ((BeforeBan[i] - searched[i]).sqrMagnitude > 0.01f) return false;
            return true;
        }
    }

    private static int m_gridFallbacks;

    /// <summary>How the next search of a road goes round the crossings it was refused with (GenerateRoadCore): a crossing on a
    /// knight's heading with an end not met (<paramref name="unmet"/>, while <paramref name="fallbackLeft"/>) keeps its site to
    /// the grid's headings (RoadPathfinder.KeepToGridHeadingsAt) and is not banned, so the site's square crossing stays open;
    /// else every crossing in <paramref name="banned"/> is banned as the search used it (its banks, and every move it lies on).
    /// True where the site was kept to the grid.</summary>
    internal static bool BanForTheNextSearch(RoadPathfinder finder, List<RoadCrossing> banned, RoadCrossing? unmet, bool fallbackLeft)
    {
        if (unmet != null && !unmet.ValleyJump && fallbackLeft && OnAKnightsHeading(unmet))
        {
            finder.KeepToGridHeadingsAt(unmet.Center, unmet.Width * 0.5f + RoadPathfinder.CellSize);
            System.Threading.Interlocked.Increment(ref m_gridFallbacks);
            return true;
        }
        foreach (RoadCrossing c in banned)
        {
            // Mistlands viaducts only: a valley viaduct is banned as the one jump it is (RoadPathfinder.BanViaduct), its
            // neighbours left open; its searched moves too, as any crossing's are.
            if (c.ValleyJump)
            {
                finder.BanViaduct(c.FromBank, c.ToBank);
                if (c.Searched != null) foreach (var (from, to) in c.Searched) finder.BanViaduct(from, to);
                continue;
            }
            finder.BanJump(c.FromBank, c.ToBank);
            if (c.Searched != null) foreach (var (from, to) in c.Searched) finder.BanJump(from, to);
        }
        return false;
    }

    /// <summary>Whether a crossing the search bought lies on a knight's heading: its jump (the longest move it was searched
    /// on, else its banks' line) is not one of the grid's eight headings, the hammer's even steps (BridgeLayout.HeadingIsPlaceable
    /// at its own tolerance; a knight's jump turned onto the hammer's nearest heading stands on an odd step).</summary>
    internal static bool OnAKnightsHeading(RoadCrossing c)
    {
        // The jump itself: the longest move the crossing lies on (its approaches' moves may run on any heading).
        Vector2 jump = c.ToBank - c.FromBank;
        if (c.Searched != null)
            foreach (var (from, to) in c.Searched)
                if ((to - from).sqrMagnitude > jump.sqrMagnitude || c.Searched.Count == 1) jump = to - from;
        if (jump.sqrMagnitude < 1f) return false;
        // The grid's eight headings are the hammer's even steps (BridgeLayout: a placeable heading, an even multiple of its step):
        // a knight's jump is any other, turned onto an odd step or not placeable at all.
        float yaw = BridgeLayout.YawDegrees(jump.normalized);
        if (!BridgeLayout.HeadingIsPlaceable(yaw)) return true;
        return Mathf.RoundToInt(StairLayout.SnapHeading(yaw) / BridgeLayout.PlaceableHeadingStep) % 2 != 0;
    }

    private static bool GenerateRoadCore(
        Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius,
        float width, string? label, List<Vector2>? networkHints, Vector2? joinedThrough, RoadRetries retries, RoadRules rules,
        bool fromNetwork = false, int? iterationLimit = null)
    {
        // The road's approach trials, remembered from its first search to its last (its searches again are calls of this one)
        // and forgotten as it ends (OneRoad).
        using var trials = OneRoad();
        if (Finder == null)
        {
            Log.LogWarning("GenerateRoad called without active pathfinder");
            return false;
        }
        // From here, anything this road asks for that preparation did not
        // provide marks the road rather than only the log.
        LocationLevelling.BeginRoad();
        // Log only: the road the [ENDS] lines name.
        StructureEnds.RoadLabel = label;
        // Where this road is refused, where its refusal says (RefusedAtABandedEnd): left null by a refusal that does not.
        t_refusedAt = null;
        var refusedAt = new List<Vector2>();
        // A staircase that could not be laid: its stretch is closed to stairs and the road searched again with them open
        // everywhere else, each failing stretch in turn, up to StairStretchRetries; then once as a plain road, else refused.
        // The road keeps every staircase that lays (no collateral).
        bool WithoutThatStaircase(RoadPathfinder finder, List<Vector2> laidOn, RoadStairRuns.LayRefusal refused)
        {
            if (retries.StairStretches >= StairStretchRetries)
            {
                // Last resort: one plain road search before the road is refused.
                // A routing fallback, not a stairs switch: there is no setting for stairs, and the plain road keeps every grade
                // cap. Refused outright after the closings, the roads lost 35 destinations over RoadSeedA-E
                // against 12 with this search.
                if (RoadsLog)
                {
                    System.Threading.Interlocked.Increment(ref m_stairRoadsUnlaid);
                    m_stairFallbacks.AddOrUpdate("a staircase could not be laid", 1, (_, n) => n + 1);
                    m_stairsFailed[LocationKey(startCenter)] = m_stairsFailed[LocationKey(endCenter)] = "a staircase could not be laid";
                    if (label != null) Log.LogDebug($"Road {label}: a staircase could not be laid on {StairStretchRetries} stretch(es) closed in turn; searched once as a plain road");
                }
                bool stairs = finder.Stairs;
                finder.Stairs = false;
                try { return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, retries, rules, fromNetwork, iterationLimit); }
                finally { finder.Stairs = stairs; }
            }
            var (from, to) = CloseThatStretch(finder, laidOn, refused);
            if (!RoadsLog) return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, retries.NextStairStretch(), rules, fromNetwork, iterationLimit);
            System.Threading.Interlocked.Increment(ref m_stretchRetries);
            if (label != null)
                Log.LogDebug($"Road {label}: staircase on path {from}..{to} could not be laid ({RoadStairRuns.Said(refused.Why)}); searched again with {finder.NoStairCells} cell(s) closed to stairs");
            int before = t_stairRunsLaidHere;
            bool built = GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, retries.NextStairStretch(), rules, fromNetwork, iterationLimit);
            if (built && t_stairRunsLaidHere > before) System.Threading.Interlocked.Increment(ref m_stretchRetriesKept);
            return built;
        }
        // The stretch whose staircase could not be laid, closed to stairs for the road's next searches; its path indices.
        (int from, int to) CloseThatStretch(RoadPathfinder finder, List<Vector2> laidOn, RoadStairRuns.LayRefusal refused)
        {
            var (from, to) = refused.Stretch;
            from = Mathf.Clamp(from, 0, laidOn.Count - 1);
            to = Mathf.Clamp(to, from, laidOn.Count - 1);
            var stretch = laidOn.GetRange(from, to - from + 1);
            // The search's own steps on that stretch too: the path may have been moved onto a road there.
            foreach (var (a, b) in finder.LastStairSteps)
                if (stretch.Exists(p => (p - a).sqrMagnitude < 144f || (p - b).sqrMagnitude < 144f)) { stretch.Add(a); stretch.Add(b); }
            finder.CloseToStairs(stretch, StairStretchReachCells);
            // The layer's verdict on this road: no mid-road entry discount in its next searches (RoadPathfinder.StairLayerRefused).
            finder.StairLayerRefused();
            return (from, to);
        }

        // A road to a location is searched to its doors (DoorsOf); one with none, to the ground at its centre.
        // A reversed Location-to-network join (t_reverseJoin) searches directly from the active tier's start points
        // to any existing road cell of the network via RoadPathfinder.FindPathToNetwork.
        PlacedLocation? startLocation = startRadius > 0f && PlacedLocations.TryGetReady(startCenter, out PlacedLocation s0) ? s0 : null;
        PlacedLocation? endLocation = endRadius > 0f && PlacedLocations.TryGetReady(endCenter, out PlacedLocation s1) ? s1 : null;
        Vector2? startAim = null, endAim = null;
        Vector2 pathStart = fromNetwork ? startCenter : RoadEndpoint.FindGround(GenerationWorld, startCenter, startRadius);
        Vector2 pathEnd = endRadius > 0f ? RoadEndpoint.FindGround(GenerationWorld, endCenter, endRadius) : endCenter;
        RoadLocationProtection.Targets searchLocations;
        List<Vector2>? path;
        if (t_reverseJoin is ReverseJoinContext rev)
        {
            searchLocations = rev.IsLandingTier && rev.Placed != null
                ? new RoadLocationProtection.Targets(rev.Placed.Centre, null, into: rev.Placed.Centre)
                : new RoadLocationProtection.Targets(SearchedInto(startCenter, startRadius, width, startLocation != null, rev.RingUsesDoors), null);
            path = Finder.FindPathToNetwork(rev.SearchStarts, RoadPathfinder.CellSize, rev.IsServed, rev.Hints, rev.TargetAllowed, searchLocations, rev.InsideDeparture, iterationLimit);
            if (Finder.AlreadyOnNetwork) return false;
            if (path != null && path.Count >= 2)
            {
                rev.FoundRoute = true;
                int picked = Math.Max(0, Math.Min(Finder.LastStartIndex, rev.Starts.Length - 1));
                ChooseReverse(rev, new ReverseChoice(rev.Starts[picked].At, rev.Starts[picked].Shape, path[path.Count - 1]));
                pathStart = rev.ChosenStart;
                endCenter = pathEnd = rev.ChosenEnd;
                if (rev.RingUsesDoors) startAim = pathStart;
            }
            else
            {
                rev.FoundRoute = false;
            }
        }
        else
        {
            IReadOnlyList<RoadDoor> startDoors = DoorsLeft(startCenter, startRadius, width, rules);
            IReadOnlyList<RoadDoor> endDoors = DoorsLeft(endCenter, endRadius, width, rules);
            bool startDoor = startDoors.Count > 0, endDoor = endDoors.Count > 0;
            searchLocations = new RoadLocationProtection.Targets(SearchedInto(startCenter, startRadius, width, startLocation != null, startDoor),
                SearchedInto(endCenter, endRadius, width, endLocation != null, endDoor));
            if (startDoor || endDoor)
            {
                // To every door at once (DoorsOf): the road ends at the ring point of the cheapest it gets to, its line into it
                // shaped by the one bend owner as any other (no straight lead-in). A location placed first is exempt from nothing,
                // as its ring point is not; a location not placed first lets the search through its own footprint, as its centre's
                // ground does.
                if (startDoor) pathStart = startDoors[0].At;
                if (endDoor) pathEnd = endDoors[0].At;
                path = Finder.FindPathBetween(SearchEnds(startDoors, pathStart), SearchEnds(endDoors, pathEnd),
                    startDoor && startLocation == null ? startCenter : pathStart, endDoor && endLocation == null ? endCenter : pathEnd, searchLocations, joinedThrough);
                if (RoadsLog)
                {
                    System.Threading.Interlocked.Increment(ref m_doorRoads);
                    if (path != null && path.Count >= 2) System.Threading.Interlocked.Increment(ref m_doorRoadsFound);
                }
                if (startDoor) startAim = pathStart = startDoors[Finder.LastStartIndex].At;
                if (endDoor) endAim = pathEnd = endDoors[Finder.LastEndIndex].At;
                NoteDoorsTaken(path != null && path.Count >= 2, startDoor ? startAim : null, endDoor ? endAim : null);
            }
            else
            {
                if (RoadsLog && (startRadius > 0f || endRadius > 0f)) System.Threading.Interlocked.Increment(ref m_doorFallbacks);
                path = Finder.FindPath(pathStart, pathEnd, iterationLimit, searchLocations, joinedThrough, SearchStats.Building);
            }
        }

        if (path == null || path.Count < 2)
        {
            if (label != null)
                Log.LogDebug($"Could not find path: {label}");
            NoteFailure(startCenter, endCenter, "no route", ranOut: Finder.LastSearchRanOut);
            CountNoRoute();
            return false;
        }

        // Whether other network already reaches each end's location, by the one reached test on the radius as asked; the
        // network does not change while this road is planned and re-routed.
        bool startReached = EndReached(startCenter, startRadius, rules), endReached = EndReached(endCenter, endRadius, rules);
        // The one entry from a searched path to a planned road (PlanSearchedPath), as the re-routes plan too.
        var finder = Finder!;
        // Read after the plan (refusedAt): never one an earlier plan on this thread left.
        RoadSpatialGrid.RefusedAt = null;
        RoadPlan planned = PlanSearchedPath(finder, path, startCenter, startRadius, endCenter, endRadius,
            startLocation != null, endLocation != null, startReached, endReached, width, searchLocations, rules);
        if (t_reverseJoin is { FoundRoute: true } searchedRev) planned.Reverse = searchedRev.Chosen;
        var searched = planned.Snapped;
        float startEdge = planned.StartEdge, endEdge = planned.EndEdge;
        switch (planned.Stop)
        {
            case PlanStop.NothingBetween:
                // The two locations are close enough that what is left between their
                // protected footprints is shorter than a road. A failed attempt
                // like any other -- the planner goes on to its next candidate, as
                // it always did. Whether the destination ends up reached is not
                // decided here: it is measured once the island is built.
                if (label != null)
                    Log.LogDebug($"Nothing to lay between the two locations once their footprints were cleared: {label}");
                NoteFailure(startCenter, endCenter, "nothing between the two footprints");
                CountRefusal(null);
                return false;
            case PlanStop.Staircase:
                return WithoutThatStaircase(finder, planned.Path, planned.StairsRefused!);
            case PlanStop.Preparation:
                if (label != null)
                    Log.LogDebug($"Road refused: preparation was incomplete for it, destination left unconnected: {label}");
                NoteFailure(startCenter, endCenter, "refused: preparation incomplete");
                CountRefusal(null);
                return false;
            case PlanStop.Duplicate:
                // It joins a way into a Location already served straight away, its other end reached too: a duplicate, dropped
                // (GenerateRoad). Flagged here only, from the road's own plan. Said of the Location whose way in it duplicates.
                if (planned.DuplicateOf is var (served, onItsRoad))
                {
                    t_reEnd ??= (served, onItsRoad, true, DuplicateKind.Joining);
                    NoteFailure(startCenter, endCenter, "refused: " + DuplicateOfRefusal(served));
                }
                return false;
        }
        path = planned.Path;
        if (planned.Plans == null && planned.Unmet == null && RoadSpatialGrid.RefusedAt is Vector2 planRefused) refusedAt.Add(planRefused);
        List<RoadCrossing> crossings = planned.Crossings;
        List<RoadStairSpan> stairs = planned.Stairs;
        var plans = planned.Plans;
        bool startAtLocation = planned.StartAtLocation, endAtLocation = planned.EndAtLocation;
        // The plan the road keeps (its first, or a re-route's): laid again from it with stairs added (WithStairsAdded).
        RoadPlan kept = planned;
        // Switchback turns too close to fit their curves, even tightened: the search climbs that
        // stretch on stairs instead, once, and carries on as road beyond it. On the five offline
        // worlds it was tried 11 times and built none with stairs (one road was built without them):
        // their staircases there could not be laid. One test world refused 22 roads for these turns.
        if (plans == null && !retries.TightTurn
            && RoadSpatialGrid.LastRefusal == SwitchbackRefusal.TurnsTooClose && RoadSwitchbacks.LastRefusalAt is Vector2 tight)
        {
            finder.OpenToStairs(new[] { tight }, TightTurnStairReachCells);
            if (!RoadsLog) return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, retries.WithTightTurn(), rules, fromNetwork, iterationLimit);
            System.Threading.Interlocked.Increment(ref m_tightTurnStairs);
            int before = t_stairRunsLaidHere;
            bool built = GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough, retries.WithTightTurn(), rules, fromNetwork, iterationLimit);
            if (built && t_stairRunsLaidHere > before) System.Threading.Interlocked.Increment(ref m_tightTurnStairsBuilt);
            if (label != null) Log.LogDebug($"Road {label}: switchback turns at {tight} too close to fit; searched again with {finder.OpenStairCells} cell(s) open to stairs: {(built ? "built" : "not built")}");
            return built;
        }
        // A climb too steep for its rests within the grade cap (RoadPitches.PlacePitches) refused the road above: a climb
        // too steep is not climbed there. It is not searched again here (a search round it builds almost none and costs
        // most of the generation time); the planner's other candidates are the way round.
        if (plans != null && (rules.EarthworkCapped || NetworkCutoff.AvoidsAny))
        {
            // A road the game cannot build as planned -- a cut or fill past the
            // terrain limit is clamped, so the surface tilts across the road
            // and jumps between the clamp and the plan -- is
            // searched again with the cells round the offending points priced
            // up, up to EarthworkRetries times; a plan with none past the
            // limit is kept, and if none is found the road is refused.
            // So is one whose writer's reach touches a zone the network goes round (IntoProtected): searched again round it,
            // never refused here; the final check of its whole footprint (WritesProtected) judges it.
            // So is one whose write would change the ground under a structure another road planned (NearAPlannedStructure):
            // searched again round it; the final check (UnderAPlannedStructure) refuses what no way round clears.
            var where = new List<Vector2>();
            ReRouteFaults faults = SafetyFaults(plans, crossings, stairs, where, rules);
            int past = faults.Total;
            if (RoadsLog && faults.NearAStructure > 0) System.Threading.Interlocked.Increment(ref m_keptClearSearched);
            // Stretches held to a road already laid far off this road's own profile are re-routed
            // round too, but never refuse a road: the fill or cut they build is a ridge beside the
            // network (at -2486,1716 a stretch held +8.8 m was a large earthwork ridge).
            int pulled = rules.EarthworkCapped ? HeldOffProfile(plans, where) : 0;
            Log.LogDebug($"Road {label}: {past} planned point(s) past the {rules.EarthworkCap:F0} m earthwork cap in {plans.Count} piece(s), {pulled} stretch(es) held over {HoldPullLimit:F0} m off its profile");
            finder.ClearEarthworkPenalty();
            for (int attempt = 0; (past > 0 || pulled > 0) && attempt < rules.EarthworkRetries; attempt++)
            {
                int cellsBefore = finder.EarthworkPenaltyCells;
                foreach (var w in where) finder.PenalizeAround(w, EarthworkPenaltyRadius);
#if ROADS_TESTS
                bool hasHook = AfterEarthworkPenalty != null;
                AfterEarthworkPenalty?.Invoke(finder);
                // PenalizeAround adds to a HashSet: if no new cells were penalized on a retry, Replan would repeat the identical search.
                if (attempt > 0 && finder.EarthworkPenaltyCells == cellsBefore && !hasHook) break;
#else
                // PenalizeAround adds to a HashSet: if no new cells were penalized on a retry, Replan would repeat the identical search.
                if (attempt > 0 && finder.EarthworkPenaltyCells == cellsBefore) break;
#endif
                var retry = Replan(finder, pathStart, pathEnd, startCenter, startRadius, endCenter, endRadius, width, startAim, endAim, startReached, endReached, rules, joinedThrough, iterationLimit);
                if (retry == null)
                {
                    Log.LogDebug($"Road {label}: earthwork re-route {attempt + 1} did not route or build ({RoadSpatialGrid.LastRefusal ?? "no route"}), {finder.EarthworkPenaltyCells} cell(s) priced up");
#if ROADS_TESTS
                    if (hasHook) continue;
#endif
                    break;
                }
                var whereRetry = new List<Vector2>();
                ReRouteFaults faultsRetry = SafetyFaults(retry.Value.plans, retry.Value.crossings, retry.Value.stairs, whereRetry, rules);
                int pastRetry = faultsRetry.Total;
                int pulledRetry = rules.EarthworkCapped ? HeldOffProfile(retry.Value.plans, whereRetry) : 0;
                Log.LogDebug($"Road {label}: earthwork re-route {attempt + 1}: {pastRetry} point(s) past the cap (was {past}), {retry.Value.crossings.Count} crossing(s), {finder.EarthworkPenaltyCells} cell(s) priced up, {finder.PenalizedWaypoints(retry.Value.path)} of {retry.Value.path.Count} waypoints in them; first offending point {(whereRetry.Count > 0 ? whereRetry[0].ToString() : "-")}, crossing {(retry.Value.crossings.Count > 0 ? retry.Value.crossings[0].FromBank + "->" + retry.Value.crossings[0].ToBank : "-")}");
                // Only a re-route the network takes as it meets it is offered: one that then crosses another road or runs
                // beside one was refused for it after it had replaced a first plan that would have been built.
                if ((pastRetry < past || (pastRetry == past && pulledRetry < pulled)) && MeetingRefusal(retry.Value.plans, out Vector2 meets, rules) is string meeting)
                {
                    Log.LogDebug(FormattableString.Invariant($"Road {label}: earthwork re-route {attempt + 1} not taken: it {meeting} at ({meets.x:F1}, {meets.y:F1})"));
                    // Priced up there too: the next attempt goes round where this one met the network, not the same way again.
                    where.Add(meets);
                    continue;
                }
                if (pastRetry < past || (pastRetry == past && pulledRetry < pulled))
                {
                    Log.LogDebug($"Road {label}: re-routed round deep earthwork, {past} -> {pastRetry} points past {rules.EarthworkCap:F0} m, {pulled} -> {pulledRetry} held off its profile");
                    System.Threading.Interlocked.Increment(ref pastRetry < past ? ref m_earthworkReroutes : ref m_pullReroutes);
                    pulled = pulledRetry;
                    faults = faultsRetry;
                    (path, crossings, plans, past, stairs, kept) = (retry.Value.path, retry.Value.crossings, retry.Value.plans, pastRetry, retry.Value.stairs, retry.Value.plan);
                    (startAtLocation, endAtLocation) = (retry.Value.startAtLocation, retry.Value.endAtLocation);
                    where = whereRetry;
                }
                else where = whereRetry.Count > 0 ? whereRetry : where;
            }
            finder.ClearEarthworkPenalty();
            // What is left past the cap refuses the road; what is left in a protected zone's reach, or at a structure another
            // road planned, is the final checks' (RoadRefusal). The counts are the kept plan's own (SafetyFaults).
            if (faults.Earthwork > 0)
            {
                // A road the game cannot build as planned is not a road: it is
                // refused, even if that leaves a destination unserved.
                bool water = crossings.Exists(c => c.Invalid && c.Shallow);
                bool throughDeck = !water && crossings.Exists(c => c.Invalid && !c.Shallow);
                bool ridge = !water && !throughDeck && HeldRidges(plans, null) > 0 && PastTerrainLimit(plans, rules.EarthworkLimit, new List<Vector2>()) == 0;
                if (!water && !throughDeck) System.Threading.Interlocked.Increment(ref m_earthworkUnavoided);
                plans = null;
                refusedAt.AddRange(where);
                RoadSpatialGrid.LastRefusal = water ? ShallowWaterRefusal : throughDeck ? DeckThroughGroundRefusal : ridge ? JunctionRidgeRefusal : EarthworkRefusal(rules);
            }
            else if (rules.EarthworkCapped && !crossings.Exists(c => c.Invalid))
                (path, crossings, plans, stairs, startAtLocation, endAtLocation, kept) = OffRidges(finder, (path, crossings, plans, stairs, startAtLocation, endAtLocation, kept), pulled,
                    pathStart, pathEnd, startCenter, startRadius, endCenter, endRadius, width, startAim, endAim, startReached, endReached, joinedThrough, rules, iterationLimit);
        }
        // The plan the road keeps is decided: a reversed join's choice is that plan's (its first search's, or the re-route it
        // took), as its commit, its location ends and its routing read it (Replan put back the choice of each re-route not taken).
        if (kept.Reverse is ReverseChoice keptChoice && t_reverseJoin is ReverseJoinContext keeping)
        {
            ChooseReverse(keeping, keptChoice);
            endCenter = keptChoice.End;
        }
        // A crossing with an end no way of meeting reaches (StructureEnds.MeetEnds) is not built: the road is searched again
        // round it. A crossing the built road does not allow (BuiltRefusal), of every kind, is not built either, nor a valley
        // viaduct a road refused outright had on it: the road is searched again without it.
        // Each is banned as the search used it (RoadCrossing.Searched): its banks, and every move it lies on. A search that
        // finds the same route again is not searched again.
        bool bansSpent = retries.CrossingBans >= CrossingRetries || retries.SameAsBeforeBan(searched);
        if (!bansSpent)
        {
            // Every crossing ban reads the ground the final check reads it on (RoadRefusal): what the road writes as it would
            // be stored, of the road as it stands here (Written, its location ends not laid yet), its own earthwork at its decks'
            // ends in it; one assembly for them all, made only for a road with a deck of its own (none read anything else).
            ManualAppend? banWritten = plans != null && HasOwnDeck(crossings) ? BanWritten(plans, crossings, stairs, rules) : null;
            string builtWhy = "";
            // Of the crossings it would store of its own (StoredCrossings, as the final check reads them): one another road
            // laid before it carries is never built by this road.
            RoadCrossing? unmet = plans != null ? BuiltRefusal(plans, StoredCrossings(crossings), out _, out builtWhy, rules, banWritten) : null;
            // A crossing whose structure would stand in a location the road does not go to is searched round as one the built
            // road does not allow is (InAnotherLocation).
            bool inLocationBan = false, noKitBan = false;
            if (plans != null && planned.Unmet == null && unmet == null
                && InAnotherLocation(plans, crossings, out _, out string inLocation, rules, banWritten) is RoadCrossing inAnother)
                (unmet, builtWhy, inLocationBan) = (inAnother, inLocation, true);
            // So is a crossing with a deck built in no kit (WithNoKit): a road is never stored over a deck with no structure.
            else if (banWritten != null && planned.Unmet == null && unmet == null
                && WithNoKit(crossings, out _, out string noKit, rules, banWritten) is RoadCrossing kitless)
                (unmet, builtWhy, noKitBan) = (kitless, noKit, true);
            var banned = planned.Unmet != null ? new List<RoadCrossing> { planned.Unmet }
                : unmet != null ? new List<RoadCrossing> { unmet }
                : plans == null ? (LastStubBetween is RoadCrossing stubbed && crossings.Contains(stubbed) ? new List<RoadCrossing> { stubbed }
                    : crossings.FindAll(c => c.ValleyJump && !c.Shared))
                : new List<RoadCrossing>();
            if (banned.Count > 0)
            {
                // A crossing on a knight's heading with an end not met: the same site is searched again on the grid's headings
                // (RoadPathfinder.KeepToGridHeadingsAt), and only that, before the failure counts as a crossing ban. The site
                // is not banned first: the ban matches any crossing within a cell of its banks, whatever its heading, so it
                // would forbid the square crossing the retry is for. Where the square crossing fails too, it is banned so.
                bool gridFallback = BanForTheNextSearch(finder, banned, planned.Unmet, retries.GridFallbacks < CrossingRetries);
                if (planned.Unmet != null) System.Threading.Interlocked.Increment(ref m_crossingsUnmetSearchedRound);
                else if (inLocationBan) System.Threading.Interlocked.Increment(ref m_inLocationSearchedRound);
                else if (noKitBan) System.Threading.Interlocked.Increment(ref m_noKitSearchedRound);
                else if (unmet != null && !unmet.ValleyJump) System.Threading.Interlocked.Increment(ref m_builtSearchedRound);
                else System.Threading.Interlocked.Increment(ref m_viaductsRefusedAtEnds);
                if (label != null && RoadsLog)
                    Log.LogDebug(FormattableString.Invariant($"[BRIDGES] road {label}: {(planned.Unmet != null ? "an end not met of " + planned.Unmet : unmet != null ? builtWhy + " at " + unmet : "refused with a viaduct")} ({banned[0].FromBank} -> {banned[0].ToBank}, {banned[0].Searched?.Count ?? 0} move(s)); searched again without it{(gridFallback ? ", the site on the grid's headings" : "")}"));
                return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough,
                    gridFallback ? retries.NextGridFallback(searched) : retries.NextCrossingBan(searched), rules, fromNetwork, iterationLimit);
            }
        }
        if (planned.Unmet != null) System.Threading.Interlocked.Increment(ref m_bridgeEndsUnmet);
        // Past the searches again, a crossing the built road does not allow, a crossing whose structure would stand in
        // another location or a deck built in no kit refuses the road with it, as a bridge with no road at one end does: the one
        // list's (RoadRefusal, below), asked of the road as it is finished.
        // A location placed before its roads: the road carried on onto its landing, on its placed ground, as
        // a road or else a staircase, as part of this road. Where neither gets there the road is refused
        // and the planner tries its other candidates: there is no approach left to lay later. Outside the
        // Mountains (ApproachStairsAt) there is no staircase but at a boss's entrance, and a road that gets no further
        // keeps its end at the ring.
        // Its location ends as every road judged with them plans them (PlanLocationEnds: generation's and an approach trial's alike):
        // its ways onto placed locations' landings, the landing it lands on a flight with, its approaches and its ends carried
        // into its locations. Whether it may be built so is the one list's (RoadRefusal), its location ends' refusals first.
        PlannedRoad? road = null;
        if (plans != null)
        {
            road = new PlannedRoad
            {
                StartCenter = startCenter, EndCenter = endCenter, Path = path, Plans = plans, Crossings = crossings, Stairs = stairs,
                Ends = new LocationEndContext(startRadius, endRadius, startAtLocation, endAtLocation, startLocation, endLocation, width, startEdge, endEdge),
            };
            PlanLocationEnds(road, label, tally: true, landOnFlight: t_capture == null, rules);
        }
        WrittenRoad? written = null;
        // Every refusal of the one list keeps its effects (its marks, its duplicate, its counts, its line), the first's too
        // where the road is then laid again with stairs added (WithStairsAdded) and refused another way.
        void Refused(Refusal refused)
        {
            plans = null;
            refusedAt.AddRange(refused.Marks);
            RoadSpatialGrid.LastRefusal = refused.Reason;
            // Its way onto a location arriving as another way into it does: a duplicate (GenerateRoad, ReEndOnAWayIn), the whole
            // road where its other end is reached too (DuplicateWhole, on the reach its plan was given), else only that stretch.
            if (refused.ReEnd is (Vector2 location, Vector2 onItsRoad))
            {
                bool whole = !refused.Farther && DuplicateWhole(NearerItsStart(location, startCenter, endCenter), startReached, endReached);
                t_reEnd ??= (location, onItsRoad, whole, refused.Farther ? DuplicateKind.KeptAtItsRingFarther
                    : refused.Reason == KeptAtItsRingRefusal ? DuplicateKind.KeptAtItsRing : DuplicateKind.SameSide);
                if (RoadsLog) Log.LogDebug(FormattableString.Invariant(
                    $"Road {label ?? "(unlabelled)"}: {(refused.Reason == KeptAtItsRingRefusal ? "kept at the ring of the location at " + location + ", meeting the road already serving it" : "arrives at the location at " + location + " the way another way into it does, whose road is")} at ({onItsRoad.x:F1}, {onItsRoad.y:F1}): a duplicate{(whole ? "" : " of its stretch there, its other end not reached")}"));
            }
            if (refused.Reason == NotLevelRefusal && RoadsLog) System.Threading.Interlocked.Increment(ref m_notLevelEnds);
            // The zones it would have written into, for an operator's road (road_connect: ManualRoads.ConnectRefusal).
            if (refused.Zones.Count > 0) t_capture?.Protected.UnionWith(refused.Zones);
            if (refused.Reason == EarthworkRefusal(rules)) System.Threading.Interlocked.Increment(ref m_earthworkFinished);
            else if (refused.Reason == GroundUnderAStructure) System.Threading.Interlocked.Increment(ref m_keptClearRefused);
            else if (refused.Reason == UnknownGroundUnderAStructure) System.Threading.Interlocked.Increment(ref m_unknownGroundRefused);
            else if (refused.Reason == StructureInAnotherLocation) System.Threading.Interlocked.Increment(ref m_inLocationRefused);
            else if (refused.Reason == DeckWithNoKit) System.Threading.Interlocked.Increment(ref m_noKitRefused);
            else if (refused.Reason.StartsWith(BuiltRoadRefusalReason, StringComparison.Ordinal)) System.Threading.Interlocked.Increment(ref m_builtRefused);
            // A bridge must have road at both ends; one was found stopping in 3 m of water.
            if (refused.Reason == DanglingRefusal)
                Log.LogWarning($"Bridge with no road beyond it on {label}: {refused.Marks[0]} -> {refused.Marks[refused.Marks.Length - 1]}; road refused");
            if (RoadsLog)
            {
                string line = FormattableString.Invariant($"{(refused.Tag != null ? refused.Tag + " road" : "Road")} {label ?? "(unlabelled)"}: {refused.Said} at ({refused.At.x:F1}, {refused.At.y:F1}); refused");
                if (refused.Tag == null) Log.LogDebug(line); else Log.LogInfo(line);
            }
        }
        Refusal? refusal = road != null ? RoadRefusal(road, out written, rules) ?? PassesTheNetwork(road.Plans) : null;
        // Refused with a foot kept on a raised landing: this road laid once more from the plan it keeps, those feet with their
        // stair added (WithStairsAdded), and asked again; built so where it passes, before the road is searched for again.
        Func<IReadOnlyCollection<Vector2>, RoadPlan>? layAgain = kept.LayAgain;
        var (relaidWithStairs, again) = WithStairsAdded<(RoadPlan, PlannedRoad?, Refusal?, WrittenRoad?)>(road?.Stairs, kept.StairsAddedAt, layAgain == null ? null : set =>
            {
                Refused(refusal!);
                RoadPlan replanned = layAgain(set);
                if (replanned.Stop != PlanStop.Planned || replanned.Plans == null) return (replanned, (PlannedRoad?)null, (Refusal?)null, (WrittenRoad?)null);
                var relaid = new PlannedRoad
                {
                    StartCenter = startCenter, EndCenter = endCenter, Path = replanned.Path, Plans = replanned.Plans, Crossings = replanned.Crossings, Stairs = replanned.Stairs,
                    Ends = new LocationEndContext(startRadius, endRadius, replanned.StartAtLocation, replanned.EndAtLocation, startLocation, endLocation, width, startEdge, endEdge),
                };
                PlanLocationEnds(relaid, label, tally: true, landOnFlight: t_capture == null, rules);
                Refusal? refusedAgain = RoadRefusal(relaid, out WrittenRoad? writtenAgain, rules) ?? PassesTheNetwork(relaid.Plans);
                return (replanned, relaid, refusedAgain, writtenAgain);
            }, r => r.Item2 == null || r.Item3 != null, StairsAddedAt.Commit, refusal);
        // Laid again (a refusal it names and a way to lay it again: both set where it ran).
        if (relaidWithStairs && refusal != null)
        {
            if (RoadsLog)
                Log.LogDebug(FormattableString.Invariant(
                    $"[FOOT] road {label ?? "(unlabelled)"}: refused at its commit ({refusal.Reason} at ({refusal.At.x:F1}, {refusal.At.y:F1})) with a foot on a raised landing; laid again with its stair added: {(again.Item2 == null ? "not planned (" + (RoadSpatialGrid.LastRefusal ?? "no reason") + ")" : again.Item3 is Refusal still ? "refused (" + still.Reason + ")" : "built")}"));
            if (again.Item2 != null && again.Item3 == null)
            {
                (kept, road, written, refusal) = (again.Item1, again.Item2, again.Item4, null);
                RoadSpatialGrid.LastRefusal = null;
                (path, plans, crossings, stairs, startAtLocation, endAtLocation) = (road.Path, road.Plans, road.Crossings, road.Stairs, again.Item1.StartAtLocation, again.Item1.EndAtLocation);
            }
            else
            {
                // Refused again another way, or not planned so: the road is refused, every refusal's effects kept.
                if (again.Item3 is Refusal other) Refused(other);
                else RoadSpatialGrid.LastRefusal = refusal.Reason;
                plans = null;
                refusal = null;
            }
        }
        Refusal? RelayAndJudge(RoadPlan replanned, out PlannedRoad relaid, out WrittenRoad? writtenAgain)
        {
            List<RoadSpatialGrid.PlannedPath> relaidPlans = replanned.Plans!;
            relaid = new PlannedRoad
            {
                StartCenter = startCenter, EndCenter = endCenter, Path = replanned.Path, Plans = relaidPlans, Crossings = replanned.Crossings, Stairs = replanned.Stairs,
                Ends = new LocationEndContext(startRadius, endRadius, replanned.StartAtLocation, replanned.EndAtLocation, startLocation, endLocation, width, startEdge, endEdge),
            };
            PlanLocationEnds(relaid, label, tally: true, landOnFlight: t_capture == null, rules);
            return RoadRefusal(relaid, out writtenAgain, rules) ?? PassesTheNetwork(relaidPlans);
        }
        // A road refused at its commit for an end of its own crossing it does not walk onto on the
        // finished ground (FinishedEndRefusal) is laid once more from the plan it keeps with that crossing's pair's next combination
        // in price order, and the next, until one is built or none is left (StructureEnds.PairRanks, the ranking a planner refusal
        // retries by: only where the pair's price moved its choice, StructureEnds.Pair), and asked again by the one list; built so
        // where it passes, before the road is searched for again. No combination left: refused as it was, every refusal's effects kept.
        if (refusal is { Reason: FinishedEndRefusal } && road != null && kept.LayAgain is Func<IReadOnlyCollection<Vector2>, RoadPlan> pairAgain
            && EndCrossingAt(road.Crossings, refusal.At) is RoadCrossing endOf
            && kept.Pairs != null && kept.Pairs.TryGetValue(StructureEnds.PairKey(endOf), out int combinations) && combinations > 1)
        {
            Refused(refusal);
            var key = StructureEnds.PairKey(endOf);
            System.Threading.Interlocked.Increment(ref StructureEnds.PairRetriedFinished);
            (RoadPlan plan, PlannedRoad road, WrittenRoad? written)? built = null;
            var ranksWas = StructureEnds.PairRanks;
            try
            {
                for (int rank = 1; rank < combinations && built == null; rank++)
                {
                    StructureEnds.PairRanks = new Dictionary<(Vector2 from, Vector2 to), int> { [key] = rank };
                    RoadPlan replanned = pairAgain(kept.StairsAddedAt!);
                    if (replanned.Stop != PlanStop.Planned || replanned.Plans == null) continue;
                    Refusal? refusedAgain = RelayAndJudge(replanned, out PlannedRoad relaid, out WrittenRoad? writtenAgain);
                    if (RoadsLog)
                        Log.LogDebug(FormattableString.Invariant(
                            $"[FINISHED] road {label ?? "(unlabelled)"}: refused at its commit for {endOf}'s end at ({refusal.At.x:F1}, {refusal.At.y:F1}); laid again with its pair's combination {rank} of {combinations}: {(refusedAgain is Refusal still ? "refused (" + still.Reason + ")" : "built")}"));
                    if (refusedAgain == null) built = (replanned, relaid, writtenAgain);
                    else Refused(refusedAgain);
                }
            }
            finally { StructureEnds.PairRanks = ranksWas; }
            if (built is var (bp, br, bw))
            {
                System.Threading.Interlocked.Increment(ref StructureEnds.PairRetryFinishedBuilt);
                (kept, road, written, refusal) = (bp, br, bw, null);
                RoadSpatialGrid.LastRefusal = null;
                (path, plans, crossings, stairs, startAtLocation, endAtLocation) = (road.Path, road.Plans, road.Crossings, road.Stairs, bp.StartAtLocation, bp.EndAtLocation);
            }
            else
            {
                RoadSpatialGrid.LastRefusal = refusal.Reason;
                plans = null;
                refusal = null;
            }
        }
        // A road refused at its commit on the finished ground (its grade or its walk,
        // FinishedRefusal) at a ford it wades, on the ford or its bank within the land road's writing reach (WadedFordAt), gives that
        // crossing its next treatment, as a crossing that fails its plan does. A river's ford: searched again without it, as a crossing
        // the built road does not allow is (BanForTheNextSearch, while bans are left). A shallow pool's: laid once more from the plan it
        // keeps with that ford's style refused at its site, the detector's next eligible style (EachTreatment's order,
        // RoadPlan.TreatAgain), and asked again by the one list; again for a ford it wades there, up to CrossingRetries styles. No
        // treatment left or refused another way: refused as it was, every refusal's effects kept.
        if (refusal is { Reason: FinishedGradeRefusal or FinishedWalkRefusal } && road != null && !bansSpent
            && WadedFordAt(road, refusal.At) is RoadCrossing { Shallow: false } riverFord)
        {
            Refused(refusal);
            BanForTheNextSearch(finder, new List<RoadCrossing> { riverFord }, null, false);
            System.Threading.Interlocked.Increment(ref FordEdgeSearchedRound);
            if (label != null && RoadsLog)
                Log.LogDebug(FormattableString.Invariant($"[BRIDGES] road {label}: {refusal.Reason} at the ford it wades {riverFord} ({riverFord.FromBank} -> {riverFord.ToBank}, {riverFord.Searched?.Count ?? 0} move(s)); searched again without it"));
            return GenerateRoadCore(startCenter, startRadius, endCenter, endRadius, width, label, networkHints, joinedThrough,
                retries.NextCrossingBan(searched), rules, fromNetwork, iterationLimit);
        }
        if (refusal is { Reason: FinishedGradeRefusal or FinishedWalkRefusal } && road != null
            && kept.TreatAgain is Func<IReadOnlyList<(Vector2 site, FordStyle style)>, RoadPlan> treatAgain
            && WadedFordAt(road, refusal.At) is RoadCrossing { Shallow: true, ShallowSite: Vector2 } waded)
        {
            Refused(refusal);
            var styles = new List<(Vector2 site, FordStyle style)>();
            RoadCrossing? ford = waded;
            (RoadPlan plan, PlannedRoad road, WrittenRoad? written)? built = null;
            for (int k = 0; k < CrossingRetries && built == null && ford is { ShallowSite: Vector2 site }; k++)
            {
                if (styles.Contains((site, ford.Style))) break;
                styles.Add((site, ford.Style));
                System.Threading.Interlocked.Increment(ref FordEdgeRetried);
                RoadPlan replanned = treatAgain(styles);
                ford = null;
                if (replanned.Stop != PlanStop.Planned || replanned.Plans == null)
                {
                    if (RoadsLog) Log.LogInfo(FormattableString.Invariant(
                        $"[FINISHED] road {label ?? "(unlabelled)"}: refused at its commit at the ford it wades at ({site.x:F1}, {site.y:F1}); its {styles[styles.Count - 1].style} refused there: not planned ({RoadSpatialGrid.LastRefusal ?? "no reason"})"));
                    break;
                }
                Refusal? refusedAgain = RelayAndJudge(replanned, out PlannedRoad relaid, out WrittenRoad? writtenAgain);
                if (RoadsLog)
                    Log.LogDebug(FormattableString.Invariant(
                        $"[FINISHED] road {label ?? "(unlabelled)"}: refused at its commit at the ford it wades at ({site.x:F1}, {site.y:F1}); its {styles[styles.Count - 1].style} refused there: {(refusedAgain is Refusal still ? "refused (" + still.Reason + ")" : "built")}"));
                if (refusedAgain == null) built = (replanned, relaid, writtenAgain);
                else
                {
                    Refused(refusedAgain);
                    if (refusedAgain.Reason is FinishedGradeRefusal or FinishedWalkRefusal) ford = WadedFordAt(relaid, refusedAgain.At);
                }
            }
            if (built is var (bp, br, bw))
            {
                System.Threading.Interlocked.Increment(ref FordEdgeBuilt);
                (kept, road, written, refusal) = (bp, br, bw, null);
                RoadSpatialGrid.LastRefusal = null;
                (path, plans, crossings, stairs, startAtLocation, endAtLocation) = (road.Path, road.Plans, road.Crossings, road.Stairs, bp.StartAtLocation, bp.EndAtLocation);
            }
            else
            {
                RoadSpatialGrid.LastRefusal = refusal.Reason;
                plans = null;
                refusal = null;
            }
        }
        if (refusal != null) Refused(refusal);
        var entries = road?.Entries ?? new List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)>();
        RoadStairRuns.FlightLanding? landing = road?.Landing;
        var carried = road?.Carried ?? new List<RoadSpatialGrid.PlannedPath>();
        // Refused with stairs on it, it is refused: stairs are always on, and a road is never searched again without them
        // (there is no flag for them, nor code to work
        // around them). The planner tries its other candidates.
        if (plans == null)
        {
            t_refusedAt = refusedAt.Count > 0 ? refusedAt : null;
            string why = RoadSpatialGrid.LastRefusal ?? "other (crossing or footprint)";
            if (label != null)
                Log.LogDebug($"Road could not be built ({why}{(why == EndNotMet && StructureEnds.LastUnmetSaid is string unmetSaid ? ": " + unmetSaid : "")}), destination left unconnected: {label}");
            NoteFailure(startCenter, endCenter, "refused: " + why, refusedAt.Count > 0 ? refusedAt[0] : null);
            CountRefusal(why);
            return false;
        }
        // Its ends arriving at their locations as road (no staircase there): the ways into those locations it adds (LocationWaysIn),
        // recorded once it is stored, here or (planned outside generation) where its plan is committed (ManualRoads.Commit). Where a
        // staircase climbs onto the location, its road's last stretch along it to the staircase's foot is that way in's too
        // (LocationWaysIn.Way.Foot). The island's start too (WayEnd).
        var waysIn = new List<(Vector2 location, LocationWaysIn.Way way)>();
        foreach (var (atStart, centre, asked, atLocation, placedLocation) in new[]
            { (true, startCenter, startRadius, startAtLocation, startLocation), (false, endCenter, endRadius, endAtLocation, endLocation) })
        {
            if (!atLocation || !WayEnd(centre, asked) || !LocationWaysIn.On(rules)) continue;
            Vector2 location = placedLocation?.Centre ?? centre;
            if (StairsAt(entries, placedLocation) == null)
            {
                if (ArrivalAt(location, atStart, plans, entries, placedLocation) is LocationWaysIn.Way way) waysIn.Add((location, way));
                continue;
            }
            var (points, heights, _) = Flatten(plans);
            if (atStart) { points.Reverse(); heights.Reverse(); }
            if (LocationWaysIn.Of(points, heights, location, locationEndIsLast: true, foot: true) is LocationWaysIn.Way toTheFoot)
                waysIn.Add((location, toTheFoot));
        }
        // Planned outside generation (PlanningWith): handed over as it would be stored, nothing stored. A road onto a
        // staircase's flight is not planned so (MeetingRefusal above): it changes a staircase already laid.
        if (t_capture != null)
        {
            t_capture.Road = new PlannedRoad
            {
                StartCenter = startCenter, EndCenter = endCenter, Path = path, Plans = plans, Crossings = crossings, Stairs = stairs,
                Entries = entries, Carried = carried, WaysIn = waysIn, Written = written,
            };
            return true;
        }

        // Stored from here on: on an island built with checkpoints, the commit permit first (CheckpointWriter); on a background
        // island, where it runs, against the land explored meanwhile (StagedIslands.Stores).
        CheckpointWriter.BeforeStoring();
        StagedIslands.Stores(() => ManualRoads.ZonesReached(written!.Footprint, written.Stored, rules));
#if ROADS_TESTS
        BeforeRoadStorage?.Invoke();
        RoadChecked?.Invoke(written!);
#endif
        // One road where two would ride along each other (RoadRide, the one owner): where this road rides the network --
        // within a road's width of a road laid before it, or of a structure that road crosses or climbs on, heading its way
        // -- it stores nothing: not its points, nor a crossing of its own there (the road that built it carries it). Asked
        // of the network as it stands before this road is stored. Stored as its final check read it (WrittenRoad): those
        // crossings, its own pieces and what its crossings change, the network unchanged since.
        var plannedCrossings = crossings;
        int crossingsBefore = crossings.Count;
        crossings = written!.Stored;
        if (crossings.Count < crossingsBefore) System.Threading.Interlocked.Add(ref RoadRide.m_crossingsRidden, crossingsBefore - crossings.Count);
        // Its own decks too: a structure replaces the road over its gap, so no piece of it runs on under its own
        // span or bridge (a neighbouring ford's piece in a pool chain did, under a deck turned onto a buildable heading).
        // A bridge whose ends the owner brings the road to (MeetsTheRoad) is left to StructureEnds' own trimming.
        // The other roads on a structure end's landing ground are raised to it with the road (StructureEnds.MeetEnds).
        CrossingGround crossingGround = written.Ground;
        crossingGround.SayMounds(GenerationWorld);
        SolveShared(plannedCrossings, rules);
        t_storingRoad = true;
        crossingGround.RaiseOthers();
        foreach (RoadCrossing c in crossings)
            if (!c.Shared)
            {
                System.Threading.Interlocked.Add(ref m_endPads, (c.FromPad ? 1 : 0) + (c.ToPad ? 1 : 0));
                System.Threading.Interlocked.Add(ref m_endShared, (c.FromShared ? 1 : 0) + (c.ToShared ? 1 : 0));
                System.Threading.Interlocked.Add(ref m_endStands, (c.FromStands ? 1 : 0) + (c.ToStands ? 1 : 0));
                foreach (var (end, which) in new[] { (c.FromEnd, "near"), (c.ToEnd, "far") })
                    if (end is StructureEnds.End { IsStructure: true } e)
                    {
                        System.Threading.Interlocked.Add(ref m_endSteps, e.StepCount);
                        System.Threading.Interlocked.Increment(ref e.Steps == 0 ? ref m_endFlat : ref e.Climbs ? ref m_endUp : ref e.Steps == 1 ? ref m_endOneStep : ref m_endMoreSteps);
                        // Log only: each end met by steps that climb from its deck, where, for a look.
                        if (e.Climbs && RoadsLog) Log.LogInfo(FormattableString.Invariant($"[ENDUP] road {label}: {which} end of the {(IsViaduct(c, rules) ? "viaduct" : c.Kind.ToString().ToLowerInvariant())} {c.FromBank} -> {c.ToBank} met by {e.StepCount} step(s) up from its deck at {e.Height:F2}: edge ({e.Edge.x:F1}, {e.Edge.y:F1}), the road at ({e.Meet.x:F1}, {e.Meet.y:F1}) height {e.MeetHeight:F2}"));
                    }
                // A structure's two ends as a pair (StructureEnds.Pair): both stepped, both flush, or one of each.
                if (c.FromEnd is StructureEnds.End { IsStructure: true } from && c.ToEnd is StructureEnds.End { IsStructure: true } to)
                    System.Threading.Interlocked.Increment(ref from.Steps != 0 != (to.Steps != 0) ? ref m_pairsOneSided : ref from.Steps != 0 ? ref m_pairsStepped : ref m_pairsFlush);
                // An end met by earthwork (StructureEnds.MeetEnds): its landing filled over ground under the road's floor.
                int earthworks = (c.FromEarthwork ? 1 : 0) + (c.ToEarthwork ? 1 : 0);
                if (earthworks == 0) continue;
                System.Threading.Interlocked.Add(ref m_endEarthworks, earthworks);
                if (RoadsLog) Log.LogInfo(FormattableString.Invariant($"[BRIDGES] road {label}: {earthworks} end(s) of the bridge {c.FromBank} -> {c.ToBank} met by earthwork, {c.FromEnd?.Steps.ToString() ?? "-"}/{c.ToEnd?.Steps.ToString() ?? "-"} steps laid"));
            }
        // Its own road raised to it with the crossings' raises, in their order (RaiseOthers): not again here.
        if (landing != null && RoadStairRuns.LayLanding(landing, raiseOwn: false, rules: rules) && RoadsLog)
            Log.LogDebug(FormattableString.Invariant($"[STAIRS] road {label ?? "(unlabelled)"}: landing at {landing.Height:F2} onto the staircase {landing.Run.From} -> {landing.Run.To}, {landing.Removed.Count} walked piece(s) under it taken away, its foot now ({landing.Foot.x:F1}, {landing.Foot.y:F1})"));
        List<RoadSpatialGrid.PlannedPath> own = written.Own;
        var decks = written.Decks;
        if (written.Ridden > 0f) System.Threading.Interlocked.Add(ref RoadRide.m_riddenCentimetres, (long)(written.Ridden * 100f));
        // The staircase a landing cut back is met at its new foot by this road (RoadStairRuns.MeetLanding).
        if (landing != null) RoadStairRuns.MeetLanding(landing, own);
        // Where its ends meet the network, the junctions' fill (RoadJunctionFillet), and where its staircases start at its
        // ends, a small level pad (RoadEndRing.PadUnder, the ring's): stored as its final check read them (Written), read
        // there on the network as it stands now, with the other roads it raises raised and the staircase it lands on cut back.
        foreach (Action<string?> say in written.PadsSaid) say(label);
        var fills = written.Fills;
        // What its commits add to the network's committed length, kept with its laid record (RoadSpatialGrid.RecordLaid).
        float laidLength = RoadSpatialGrid.CommitRoad(own, committed: Committed(label, "road"), decks: decks, ownChecked: true);
        RoadJunctionFillet.Commit(fills, label);
        foreach (var pad in written.Pads)
        {
            RoadSpatialGrid.CommitLevelled(pad.Points, pad.Heights, pad.Width, unpainted: true);
            RoadOwners.Record(label, "start pad", pad.Points);
            // Its points under its staircase's walked pieces, as FinishedRefusal reads them (OffItsWalkedPieces): the offline gate's too.
            if (RoadOwners.Enabled && pad.UnderAWalkedPiece is List<bool> under)
                RoadOwners.Record(label, RoadOwners.PadUnderAWalkedPiece, pad.Points.Where((_, i) => i < under.Count && under[i]).ToList());
        }
        if (fills.Count > 0) System.Threading.Interlocked.Add(ref m_junctionFills, fills.Count);
        // Its structures' railing and parapet clips, as the one list passed them, kept for the log.
        NetworkGround.Keep(written.Footprint.Clipped);
        // Its last-resort pitches, as the one list judged them (RoadRefusal: its pieces, ends carried on and ways onto landings).
        foreach (RoadPitches.Pitch p in RoadPitches.Record(written.Footprint.Pitches))
            Log.LogDebug(FormattableString.Invariant(
                $"[PITCH] road {label ?? "(unlabelled)"}: {p.Length:F1} m at up to {p.Steepest:P0} from ({p.Points[0].x:F1}, {p.Points[0].y:F1}) to ({p.Points[p.Points.Count - 1].x:F1}, {p.Points[p.Points.Count - 1].y:F1}), for {RoadPitches.LastResortRunFor ?? "-"}; island {CrossIslandReads.Me}"));
        IslandActivity?.BuiltBridges(crossings.Count(IsABridgeOfItsOwn));
        // Its ways onto its locations' landings, its ends carried into them and its staircases, as its final check read them
        // (written.Ends, written.RunOf): the road's own pieces into the location owned before anything of it was stored.
        var deferredLandings = new List<(PlacedLocation placed, EntranceArrivals.Arrival? arrival, Vector2 ended)>();
        for (int e = 0; e < entries.Count; e++)
        {
            var (entryLocation, entryRoad, entryStairs, entryArrival) = entries[e];
            if (written.Ends.EntryRoads[e] is List<RoadSpatialGrid.PlannedPath> entryPieces)
            {
                laidLength += RoadSpatialGrid.CommitRoad(entryPieces, intoLocation: true, committed: Committed(label, "onto a landing"), ownChecked: true);
                LandedAsBuilt(entryLocation, entryArrival, EntryEnd(entryLocation, entryRoad, null), road?.Rungs, entryRoad?.Width ?? 0f);
                if (RoadsLog && label != null) Log.LogDebug($"Road {label}: carried on onto the landing, {entryRoad!.TotalLength:F0} m of road into the location");
            }
            if (entryStairs != null)
            {
                JoinNetwork(written.RunOf(entryStairs.Plan), entryStairs.Plan, entryStairs.Kit, atLocation: true, rules);
                RoadStairRuns.TallyRing(entryStairs.Plan);
                LandedAsBuilt(entryLocation, entryArrival, EntryEnd(entryLocation, null, entryStairs), road?.Rungs, RoadStairRuns.WidthOf(entryStairs.Plan));
                if (RoadsLog && label != null) Log.LogDebug($"Road {label}: carried on onto the landing, {entryStairs.Kit.Name} staircase {entryStairs.Plan.Rise:F0} m {(entryStairs.Plan.Reversed ? "down" : "up")}");
            }
            if (entryRoad == null && entryStairs == null)
            {
                // Ended where its staircase onto the landing would have started, or started on the landing itself
                // (reversed Location-to-network join): landed after the road's own staircases join the network below so
                // NetworkNear sees road and staircase pieces alike.
                Vector2 ended = t_reverseJoin is { IsLandingTier: true } && road!.Path.Count > 0
                    ? road.Path[0]
                    : EntryEnd(entryLocation, null, null, road!.Path);
                deferredLandings.Add((entryLocation, entryArrival, ended));
            }
        }
        // The rungs its ends were kept at their locations' rings on, as laid (for the log).
        if (road != null)
            foreach (var (location, rung) in road.Rungs)
                if (!entries.Exists(e => ReferenceEquals(e.placedLocation, location)))
                {
                    EntranceArrivals.Ring(location, rung);
                    WalkOnAtRing(road, location, rung);
                }
        // Its ends arriving at their locations as road (no staircase there): ways into those locations from now on (LocationWaysIn).
        foreach (var (location, way) in waysIn) LocationWaysIn.Record(location, way);
        for (int e = 0; e < carried.Count; e++)
        {
            laidLength += RoadSpatialGrid.CommitRoad(written.Ends.CarriedRoads[e], intoLocation: true, committed: Committed(label, "carried into its location"), ownChecked: true);
            System.Threading.Interlocked.Increment(ref m_carriedToEdge);
            if (RoadsLog && label != null) Log.LogDebug($"Road {label}: carried on to its location's edge, {carried[e].TotalLength:F1} m into the location");
        }
        // The road as stored, in travel order, with its fills' and pads' stretches along its line as its ridge judge read them, for the
        // ridge judge of a later road that meets it (RoadSpatialGrid.JoinedAt) and the offline gate.
        var laidExtras = new List<RoadSpatialGrid.PlannedPath>();
        for (int e = 0; e < entries.Count; e++) if (written.Ends.EntryRoads[e] is List<RoadSpatialGrid.PlannedPath> entryLaid) laidExtras.AddRange(entryLaid);
        for (int e = 0; e < carried.Count; e++) laidExtras.AddRange(written.Ends.CarriedRoads[e]);
        int laidRoad = RoadSpatialGrid.RecordLaid(RoadRidges.WithEnds(InTravelOrder(own, laidExtras), written.Footprint.AtEnds), label, committed: laidLength);
#if ROADS_TESTS
        WhileStoringRoad?.Invoke(crossings);
#endif
        foreach (RoadStairSpan stair in stairs)
        {
            StairStructures.MarkLaid(path.GetRange(stair.FromIndex, stair.ToIndex - stair.FromIndex + 1));
            if (stair.Existing) continue;
            RoadStairRuns.TallyRing(stair, plans);
            JoinNetwork(written.RunOf(stair.Plan), stair.Plan, stair.Kit, atLocation: false, rules);
        }
        foreach (var (entryLocation, entryArrival, ended) in deferredLandings)
        {
            LandedAsBuilt(entryLocation, entryArrival, ended, road!.Rungs, road.Ends.Width);
            if (RoadsLog && label != null) Log.LogDebug(FormattableString.Invariant($"Road {label}: landed at ({ended.x:F1}, {ended.y:F1})"));
        }
        // Each flight off a deck its ends were met by joins the network as a staircase (DeckFlightRuns).
        foreach (var (c, end, flight, run) in DeckFlightRuns(crossings, own))
        {
            JoinNetwork(run, flight.Plan, flight.Kit, atLocation: false, rules);
            if (CountsShown) System.Threading.Interlocked.Increment(ref m_deckFlights);
            IslandTally? flightsBy = Tally;
            if (flightsBy != null) System.Threading.Interlocked.Increment(ref flightsBy.DeckFlights);
            bool offABridge = !BridgeStructures.IsViaduct(c, GenerationWorld!, rules);
            if (offABridge)
            {
                if (CountsShown) System.Threading.Interlocked.Increment(ref m_bridgeDeckFlights);
                if (flightsBy != null) System.Threading.Interlocked.Increment(ref flightsBy.BridgeDeckFlights);
            }
            Log.LogDebug(FormattableString.Invariant(
                $"[VEND] flight {(flight.Climbs ? "up" : "down")} off the {(offABridge ? "bridge (" + c.Kind + (c.Kit is BridgeStructures.Kit fk ? ", " + fk : "") + ", " + flight.Kit.Name + " flight)" : "viaduct")} deck at ({end.Edge.x:F1}, {end.Height:F1}, {end.Edge.y:F1}) to the road at ({flight.Foot.x:F1}, {flight.FootHeight:F1}, {flight.Foot.y:F1}): {flight.Plan.Stairs} stairs, {flight.Plan.Turns} turns, {flight.Plan.Switchbacks} switchbacks, {flight.Plan.Rise:F0} m rise, {flight.Plan.WalkedLength:F0} m walked, longest flight {flight.Plan.LongestFlight}, {flight.Plan.ShapedRows} rows and {flight.Plan.ShapedWedges} wedges shaped, deepest cut {flight.Plan.MaxCut:F1} m, {flight.CutVolume:F0} m3 cut"));
        }
        crossingGround.CommitGround();
        if (rules.BridgeEndsToWater)
        {
            foreach (var c in crossings)
            {
                if (c.FromLand is Vector2 f) { System.Threading.Interlocked.Increment(ref m_offLandEnds); Log.LogDebug($"Bridge end off land on {label}: {f} -> {c.FromBank}"); }
                if (c.ToLand is Vector2 t) { System.Threading.Interlocked.Increment(ref m_offLandEnds); Log.LogDebug($"Bridge end off land on {label}: {t} -> {c.ToBank}"); }
            }
        }

        if (networkHints != null)
            for (int i = 0; i < path.Count; i += 8)
            {
                // Joins aim at these hints, so none may lie on a crossing: a
                // later road joined an earlier bridge's waypoint in mid-river
                // and built a second bridge out to it, ending mid-river.
                bool onCrossing = false;
                foreach (var crossing in plannedCrossings)
                    if (i >= crossing.FromIndex && i <= crossing.ToIndex) { onCrossing = true; break; }
                // Nor on a staircase: there is no road there to join.
                foreach (var stair in stairs)
                    if (i >= stair.FromIndex && i <= stair.ToIndex) { onCrossing = true; break; }
                if (!onCrossing) { networkHints.Add(path[i]); IslandNetworkChanged(); }
            }
        m_islandRoads++;
        int roadNumber;
        // Each crossing's kind decided once, as it is stored (BridgeStructures.DecideKind): a viaduct, or a deck whose kit
        // is chosen when it is first built. Decided before the lock every island records its roads under: a viaduct's
        // test samples its piers and ends.
        foreach (RoadCrossing c in crossings) BridgeStructures.DecideKind(c, GenerationWorld, rules);
        foreach (RoadCrossing c in crossings) c.Island = CrossIslandReads.Tag;
        lock (m_recordGate)
        {
            m_roadCrossings.AddRange(crossings);
            roadNumber = ++s_roadNumbers;
            if (CountsShown) m_roadsGeneratedCount++;
            if (Tally is IslandTally tally) tally.Roads++;
        }
        IslandNetworkChanged();
        LayViaducts(crossings, label, rules);
        foreach (var c in crossings)
            if (c.Shallow && c.ShallowNote != null) Log.LogDebug("  " + c.ShallowNote);

        if (path.Count > 0)
        {
            string pinLabel = label ?? $"Road {roadNumber}";
            RecordStart(path[0], pinLabel);
        }
#if ROADS_TESTS
        AfterStoringRoad?.Invoke();
#endif
        if (crossings.Count > 0 && label != null)
            Log.LogDebug($"Road {label}: {crossings.Count} river crossing(s)");
        if (RoadsLog && stairs.Count > 0 && label != null)
            Log.LogDebug($"Road {label}: {stairs.Count} staircase(s), {string.Join(", ", stairs.ConvertAll(st => $"{st.Kit.Name} {st.Plan.Rise:F0} m up"))}");

        if (label != null)
            Log.LogDebug($"Generated road: {label} ({path.Count} waypoints)");
        // Where an end of it lies on another road's end, the two are one road turning there.
        BendJoinsAtEnds(laidRoad, CrossIslandReads.Me, rules, networkHints);
        NoteBuilt(startCenter, endCenter);

        return true;
    }

    /// <summary>Why a road whose footprint reaches a zone the network goes round is refused (<see cref="WritesProtected"/>).</summary>
    internal const string ProtectedZoneRefusal = "it would write into a zone the network leaves as it is";

    /// <summary>The crossings a road stores of its own: none another road laid before it carries (RoadRide.RidesCrossing, the
    /// one owner of where two roads ride along each other), read off the network as it stands.</summary>
    private static List<RoadCrossing> StoredCrossings(List<RoadCrossing> crossings)
    {
        if (crossings.Count == 0) return new List<RoadCrossing>(0);
        var pts = new List<Vector2>(crossings.Count * 3);
        for (int i = 0; i < crossings.Count; i++)
        {
            RoadCrossing c = crossings[i];
            pts.Add(c.FromBank); pts.Add(c.Center); pts.Add(c.ToBank);
        }
        using RoadRide.Lease lease = RoadRide.RentAround(pts, RoadRide.Reach);
        RoadRide.Lines crossingLines = lease.Lines;
        var kept = new List<RoadCrossing>(crossings.Count);
        for (int i = 0; i < crossings.Count; i++)
            if (!RoadRide.RidesCrossing(crossingLines, crossings[i])) kept.Add(crossings[i]);
        return kept;
    }

    /// <summary>
    /// What a road writes, as it would be stored (<see cref="Footprint"/>, a manual road's append's assembly), off the network as
    /// it stands before this road changes it, and the crossings it stores of its own (<see cref="StoredCrossings"/>): its own
    /// pieces (<see cref="OwnPieces"/>), its junctions' fill (RoadJunctionFillet), its staircases' start pads
    /// (RoadStairRuns.StartPads), what its crossings change (<see cref="GroundOf"/>: the other roads it raises, the cuts under its
    /// decks, its mounds), its staircases and their cuts, and with <paramref name="entries"/> its ways onto its locations' landings,
    /// its ends carried into them and its approaches. Read by the one list of refusals (<see cref="RoadRefusal"/>:
    /// <see cref="UnderAPlannedStructure"/>, <see cref="WritesProtected"/>) and stored as it was read (<see cref="WrittenRoad"/>:
    /// generation's commit and a manual road's append); nothing said or counted (it is, as the road is stored: its pads'
    /// counts and lines kept for its commit, <see cref="WrittenRoad.PadsSaid"/>). <paramref name="path"/>: its search path,
    /// where known, whose points its own staircases are recorded at (<see cref="RunOf"/>, as generation lays them).
    /// <paramref name="landing"/>: the landing it is laid onto a staircase's flight with: the staircase's own road it raises
    /// is among the roads it raises, and its fills and pads are read on the network as it will stand once those roads are
    /// raised and that staircase is cut back (<see cref="Proposed"/>), so the commit stores what was checked.
    /// </summary>
    private static WrittenRoad Written(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs,
        List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)> entries, List<RoadSpatialGrid.PlannedPath> carried,
        RoadRules rules, IReadOnlyList<Vector2>? path = null, RoadStairRuns.FlightLanding? landing = null, LaidAtEnds? atEnds = null)
    {
        var laid = stairs.Where(st => !st.Existing).ToList();
        LaidAtEnds at = atEnds ?? AtEnds(plans, crossings, OwnStairs(stairs, entries), landing, whole: true, rules);
        if (!at.Whole) throw new InvalidOperationException("a road written from what it lays at its ends read without its whole ground");
        LocationEnds ends = LocationEnds.Of(new PlannedRoad { Entries = entries, Carried = carried });
        ManualAppend footprint = Footprint(at.Own, laid, ends, at.Ground, at.Fills, at.Pads, path);
        footprint.Landing = landing;
        footprint.AtEnds.AddRange(at.Lines);
        return new WrittenRoad(footprint, at.Stored, at.Own, at.Ridden, at.Decks, at.Fills, at.Pads, at.PadsSaid, ends);
    }

    /// <summary>The staircases a road lays of its own (<see cref="Written"/>, <see cref="AtEnds"/>): those of <paramref name="stairs"/>
    /// no road laid before it, its approaches and its entries' staircases.</summary>
    private static List<RoadStairSpan> OwnStairs(IReadOnlyList<RoadStairSpan> stairs,
        List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)>? entries = null)
    {
        var own = stairs.Where(st => !st.Existing).ToList();
        if (entries != null) foreach (var entry in entries) if (entry.stairs != null) own.Add(entry.stairs);
        return own;
    }

    /// <summary>
    /// What a road lays at its ends besides its own pieces, as its commit stores it (<see cref="Written"/>) and as its ridge
    /// judge reads it (<see cref="Ridges(List{RoadSpatialGrid.PlannedPath}, IReadOnlyList{RoadCrossing}, IReadOnlyList{RoadRidges.AtEnd})"/>):
    /// its own pieces (<see cref="OwnPieces"/> of the crossings it stores, <see cref="StoredCrossings"/>), its junctions' fill
    /// (RoadJunctionFillet.For) and its staircases' start pads (RoadStairRuns.StartPads), read on the network as it will stand
    /// once its <see cref="Proposed"/> changes are made (the other roads its crossings raise, <see cref="RaisedBy"/>, and a
    /// staircase it lands on cut back), with each fill's and pad's stretch along the road's line (<see cref="Lines"/>,
    /// RoadRidges.AtEnd). One computation: the check reads the lines of the fills and pads the commit stores. With
    /// <paramref name="whole"/>, the whole ground its crossings change (<see cref="GroundOf"/>, what it writes); without, only
    /// the roads they raise (what its fills and pads read: the same raises).
    /// </summary>
    internal sealed class LaidAtEnds
    {
        public readonly List<RoadCrossing> Stored;
        public readonly List<RoadSpatialGrid.PlannedPath> Own;
        public readonly float Ridden;
        public readonly List<RoadRide.Segment> Decks;
        public readonly CrossingGround Ground;
        public readonly bool Whole;
        public readonly List<RoadSpatialGrid.PlannedPath> Fills, Pads;
        public readonly List<Action<string?>> PadsSaid;
        /// <summary>Each fill's and pad's stretch along the road's line, from the piece end it goes on from.</summary>
        public readonly List<RoadRidges.AtEnd> Lines;
        /// <summary>Its staircases' start pads their own cuts dig away (RoadEndRing.DugAway): where and why.</summary>
        public readonly List<(Vector2 at, string why)> Dug;
        public LaidAtEnds(List<RoadCrossing> stored, List<RoadSpatialGrid.PlannedPath> own, float ridden, List<RoadRide.Segment> decks, CrossingGround ground,
            bool whole, List<RoadSpatialGrid.PlannedPath> fills, List<RoadSpatialGrid.PlannedPath> pads, List<Action<string?>> padsSaid, List<RoadRidges.AtEnd> lines,
            List<(Vector2 at, string why)> dug) =>
            (Stored, Own, Ridden, Decks, Ground, Whole, Fills, Pads, PadsSaid, Lines, Dug) = (stored, own, ridden, decks, ground, whole, fills, pads, padsSaid, lines, dug);
    }

    /// <summary>What a road lays at its ends (<see cref="LaidAtEnds"/>), of its <paramref name="plans"/> and
    /// <paramref name="crossings"/>, with its own staircases <paramref name="ownStairs"/> (<see cref="OwnStairs"/>) and the
    /// staircase it is laid onto with <paramref name="landing"/>.</summary>
    internal static LaidAtEnds AtEnds(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> ownStairs,
        RoadStairRuns.FlightLanding? landing, bool whole, RoadRules rules)
    {
        List<RoadCrossing> stored = StoredCrossings(crossings);
        var own = OwnPieces(plans, stored, out float ridden, out var decks, rules);
        CrossingGround ground = whole ? GroundOf(stored, rules, say: false) : RaisedBy(stored);
        if (landing != null) ground.AddLanding(landing.Others);
        var proposed = new Proposed(ground.Raises(), landing);
        var lines = new List<RoadRidges.AtEnd>();
        var fills = RoadJunctionFillet.For(own, GenerationWorld, crossings, ownStairs, proposed, lines, rules);
        var said = new List<Action<string?>>();
        var dug = new List<(Vector2 at, string why)>();
        var pads = RoadStairRuns.StartPads(own, ownStairs, GenerationWorld, null, false, proposed, said, rules, lines, dug);
        return new LaidAtEnds(stored, own, ridden, decks, ground, whole, fills, pads, said, lines, dug);
    }

    /// <summary>
    /// The network as it will stand once a road's changes besides its own points are made, as its checks read it before they
    /// are (<see cref="Written"/>): the other roads it raises at their new heights (by the commit's own rule,
    /// RoadSpatialGrid.Raises), and the staircase it lands on (<paramref name="landing"/>, RoadStairRuns.LayLanding) cut back.
    /// What its junctions' fill (RoadJunctionFillet.For, through RoadRide.Around) and its staircases' start pads
    /// (RoadStairRuns.StartPads) read of the network.
    /// </summary>
    internal sealed class Proposed
    {
        private readonly RoadSpatialGrid.Raises m_raised;
        private readonly StairRun? m_standing, m_trimmed;
        internal Proposed(RoadSpatialGrid.Raises raised, RoadStairRuns.FlightLanding? landing)
        {
            m_raised = raised;
            (m_standing, m_trimmed) = (landing?.Run, landing?.Trimmed);
        }

        /// <summary>A stored point, read by island worker <paramref name="me"/>, at the height it is raised to.</summary>
        internal RoadSpatialGrid.RoadPoint AsRaised(RoadSpatialGrid.RoadPoint rp, int me)
        {
            if (m_raised.To(rp, me, out float to)) rp.h = to;
            return rp;
        }

        /// <summary>The staircases as they will stand: the one landed on cut back.</summary>
        internal IEnumerable<StairRun> Runs(IEnumerable<StairRun> runs) =>
            m_standing == null ? runs : runs.Select(r => ReferenceEquals(r, m_standing) ? m_trimmed! : r);
    }

    /// <summary>
    /// What a road writes as the refusals read it (<see cref="Written"/>, <see cref="RoadRefusal"/>), and what its commit
    /// stores from it, so it stores what was checked: its footprint (<see cref="Footprint"/>, a manual road's append), the
    /// crossings it stores of its own (<see cref="StoredCrossings"/>), its own pieces (<see cref="OwnPieces"/>) with the
    /// metres it rides and its decks kept clear, and what its crossings change (<see cref="Ground"/>: the roads it raises, the
    /// cuts and the mounds).
    /// </summary>
    internal sealed class WrittenRoad
    {
        public readonly ManualAppend Footprint;
        public readonly List<RoadCrossing> Stored;
        public readonly List<RoadSpatialGrid.PlannedPath> Own;
        public readonly float Ridden;
        public readonly List<RoadRide.Segment> Decks;
        /// <summary>Its junctions' fill and its staircases' start pads, as its checks read them (in <see cref="Footprint"/> too).</summary>
        public readonly List<RoadSpatialGrid.PlannedPath> Fills, Pads;
        /// <summary>The counts and lines its start pads make, made as they are stored, with the road's label.</summary>
        public readonly List<Action<string?>> PadsSaid;
        /// <summary>What it lays at its locations' ends: its ways onto placed locations' landings and its ends carried into them,
        /// each as it is stored (<see cref="LocationEnds.EntryRoads"/>, <see cref="LocationEnds.CarriedRoads"/>).</summary>
        public readonly LocationEnds Ends;
        public CrossingGround Ground => Footprint.Ground;
        public WrittenRoad(ManualAppend footprint, List<RoadCrossing> stored, List<RoadSpatialGrid.PlannedPath> own, float ridden, List<RoadRide.Segment> decks,
            List<RoadSpatialGrid.PlannedPath> fills, List<RoadSpatialGrid.PlannedPath> pads, List<Action<string?>> padsSaid, LocationEnds ends) =>
            (Footprint, Stored, Own, Ridden, Decks, Fills, Pads, PadsSaid, Ends) = (footprint, stored, own, ridden, decks, fills, pads, padsSaid, ends);

        /// <summary>The staircase it stores for <paramref name="plan"/>, as its checks read it (<see cref="ManualAppend.Runs"/>).</summary>
        public StairRun RunOf(StairPlan plan)
        {
            foreach (var (run, p, _) in Footprint.Runs) if (ReferenceEquals(p, plan)) return run;
            throw new InvalidOperationException("a staircase stored that its checks did not read");
        }
    }

    /// <summary>
    /// Where a generated road's whole footprint reaches a zone the network goes round (<see cref="NetworkCutoff.Protected"/>):
    /// the road point nearest the first such zone, or null where it reaches none; <paramref name="reached"/>: every such zone.
    /// The footprint is the road as a manual road's
    /// append reads it (<see cref="Written"/>, ManualRoads.ZonesReached), and its bridges' pieces.
    /// </summary>
    private static Vector2? WritesProtected(List<RoadSpatialGrid.PlannedPath> plans, WrittenRoad written, out List<Vector2s> reached, RoadRules rules)
    {
        reached = NetworkCutoff.Protected(ManualRoads.ZonesReached(written.Footprint, written.Stored, rules));
        if (reached.Count == 0) return null;
        Vector3 centre = ZoneSystem.GetZonePos(reached[0]);
        Vector2 zone = new(centre.x, centre.z), nearest = plans[0].Points[0];
        foreach (RoadSpatialGrid.PlannedPath plan in plans)
            foreach (Vector2 p in plan.Points)
                if ((p - zone).sqrMagnitude < (nearest - zone).sqrMagnitude) nearest = p;
        return nearest;
    }

    /// <summary>
    /// What a road's crossings change besides the road itself, the one list a generated road and a manual road both store
    /// with it: the other roads on an end's landing raised to it (StructureEnds.MeetEnds), the ground cut under each
    /// deck (<see cref="CrossingGround.Cuts"/>),
    /// and the mounds under its structures' limiting piers and footings (<see cref="CrossingGround.Mounds"/>).
    /// </summary>
    internal sealed class CrossingGround
    {
        /// <summary>The other roads' points on the landings of the road's own crossings' ends, each to its new height.</summary>
        public readonly List<(RoadSpatialGrid.RoadPoint at, float to)> Raised = new();
        /// <summary>The ground cut under every deck to its underside (BridgeStructures.GroundUnderDeck), <see cref="CutWidth"/>
        /// wide.</summary>
        public readonly List<Vector3> Cuts = new();
        public static float CutWidth => BridgeLayout.EndStairsWidth;
        /// <summary>The mounds under its own structures' limiting piers and stair footings (StructureGround.Mound): a
        /// viaduct's (DvergrViaduct.Mounds), a stone bridge's (BridgeStructures.StoneMounds), each stored as mound points,
        /// ground and not road (<see cref="MoundPlans"/>, RoadSpatialGrid.RoadPoint.mound).</summary>
        public readonly List<StructureGround.Mound> Mounds = new();
        /// <summary>Each crossing's mounds, as <see cref="SayMounds"/> says them.</summary>
        internal readonly List<(RoadCrossing c, bool viaduct, List<StructureGround.Mound> mounds)> Mounded = new();

        /// <summary>One <c>[MOUND]</c> line per crossing with mounds (<see cref="MoundLine"/>): said as the road is stored, of
        /// the ground its checks read (<see cref="GroundOf"/> with say false).</summary>
        public void SayMounds(WorldGenerator world)
        {
            foreach (var (c, viaduct, mounds) in Mounded) Log.LogInfo(MoundLine(c, viaduct, mounds, world));
        }

        /// <summary>The mounds as the road pieces they are stored as (StructureGround.Mound.Plan).</summary>
        public List<RoadSpatialGrid.PlannedPath> MoundPlans() => Mounds.ConvertAll(m => m.Plan());

        /// <summary>Where in <see cref="Raised"/> the landing's raises begin (<see cref="AddLanding"/>), or -1: none.</summary>
        private int m_landingFrom = -1;

        /// <summary>A landing's raises (RoadStairRuns.FlightLanding.Others) after the crossings' (RoadStairRuns.LayLanding writes them
        /// after the crossings' are written): in <see cref="Raised"/>, the second stage of <see cref="Raises"/>.</summary>
        public void AddLanding(List<(RoadSpatialGrid.RoadPoint at, float to)> others)
        {
            m_landingFrom = Raised.Count;
            Raised.AddRange(others);
        }

        /// <summary>The raises as one ordered transformation (RoadSpatialGrid.Raises): the crossings', then a landing's on the
        /// heights they leave. What its checks predict (RoadTerrainModifier.AsStored) and its commit writes, once.</summary>
        public RoadSpatialGrid.Raises Raises() => m_landingFrom < 0 ? new RoadSpatialGrid.Raises(Raised)
            : new RoadSpatialGrid.Raises(new IReadOnlyList<(RoadSpatialGrid.RoadPoint at, float to)>[]
                { Raised.GetRange(0, m_landingFrom), Raised.GetRange(m_landingFrom, Raised.Count - m_landingFrom) });

        /// <summary>The other roads raised (generation: before the road is stored, so its junctions meet them as raised), a
        /// landing's after the crossings', once (<see cref="Raises"/>).</summary>
        public void RaiseOthers() => RoadSpatialGrid.SetRoadHeights(Raises());

        /// <summary>The cuts stored (generation: once the road and its staircases are).</summary>
        public void CommitGround()
        {
            if (Cuts.Count > 0) RoadSpatialGrid.CommitCuts(Cuts, CutWidth);
            foreach (RoadSpatialGrid.PlannedPath mound in MoundPlans())
                RoadSpatialGrid.CommitLevelled(mound.Points, mound.Heights, mound.Width, mound: true);
        }
    }

    /// <summary>The raises of <paramref name="crossings"/> (<see cref="CrossingGround.Raised"/>: of those it builds, not of one
    /// shared with a road laid before, which that road raised): the first part of <see cref="GroundOf"/>, and what a road's
    /// fills and pads read the network through (<see cref="AtEnds"/>).</summary>
    private static CrossingGround RaisedBy(List<RoadCrossing> crossings)
    {
        var ground = new CrossingGround();
        foreach (RoadCrossing c in crossings)
            if (!c.Shared)
                foreach (var raised in new[] { c.FromRaised, c.ToRaised })
                    if (raised != null) ground.Raised.AddRange(raised);
        return ground;
    }

    /// <summary><see cref="CrossingGround"/> of <paramref name="crossings"/>: the raises of those it builds (not of one shared
    /// with a road laid before, which that road raised), and where crossings are built over water
    /// (its ends met under the bridge-end rules, RoadCrossing.EndsToWater) the ground cut under every deck. Each
    /// crossing with mounds says them (<see cref="MoundLine"/>) but where <paramref name="say"/> is false (a check reading what
    /// the road would write: it says them as it is stored).</summary>
    internal static CrossingGround GroundOf(List<RoadCrossing> crossings, RoadRules rules, bool say = true)
    {
        CrossingGround ground = RaisedBy(crossings);
        var world = GenerationWorld;
        // The mounds under its own structures' limiting piers and footings, decided now its route is chosen and its ends met.
        foreach (RoadCrossing c in crossings)
            if (!c.Shared && BridgeStructures.HasDeck(c))
            {
                bool viaduct = IsViaduct(c, rules);
                List<StructureGround.Mound> mounds = viaduct ? DvergrViaduct.Mounds(c, world, rules) : BridgeStructures.StoneMounds(c, world, rules);
                if (mounds.Count == 0) continue;
                ground.Mounds.AddRange(mounds);
                ground.Mounded.Add((c, viaduct, mounds));
                if (say) Log.LogInfo(MoundLine(c, viaduct, mounds, world));
            }
        foreach (var c in crossings)
        {
            if (!c.EndsToWater || !BridgeStructures.HasDeck(c)) continue;
            float span = Vector2.Distance(c.FromBank, c.ToBank);
            if (span < 2f) continue;
            // Under every deck, of every kit, to its underside: no ground pokes up through it, at an end met level (its road
            // run on under the deck's end at the walking surface, StructureEnds.JoinOverlap) or one a flight leaves.
            ground.Cuts.AddRange(BridgeStructures.GroundUnderDeck(c, world, CrossingGround.CutWidth * 0.5f, rules));
        }
        return ground;
    }

    /// <summary>One <c>[MOUND]</c> line for a crossing whose road stores mounds under its structure (<see cref="GroundOf"/>):
    /// where, the kit, and each mound's raise over the lowest natural ground under it, and whether it stands in water. It
    /// decides nothing.</summary>
    private static string MoundLine(RoadCrossing c, bool viaduct, List<StructureGround.Mound> mounds, WorldGenerator world)
    {
        var raises = new List<string>();
        foreach (StructureGround.Mound m in mounds)
        {
            float low = float.PositiveInfinity;
            foreach (Vector2 p in m.Points) low = Mathf.Min(low, NaturalGround.ForDiagnostics(p.x, p.y, world));
            raises.Add(FormattableString.Invariant($"{m.Top - low:F2}{(RoadWater.Wet(low) ? " in water" : "")}"));
        }
        return FormattableString.Invariant($"[MOUND] {(viaduct ? "viaduct" : "stone bridge")} ({c.Center.x:F1}, {c.Center.y:F1}) from ({c.FromBank.x:F1}, {c.FromBank.y:F1}) to ({c.ToBank.x:F1}, {c.ToBank.y:F1}): {mounds.Count} mound(s) raised {string.Join(", ", raises)} m");
    }

    /// <summary>
    /// The ground the planner sees, the levelled ground before roads (<see cref="GroundBeforeRoads(WorldGenerator)"/>) with
    /// each strip a deck end was walked in from (<see cref="RoadCrossing.FromLand"/>) lowered to
    /// a straight ramp between the old and new banks. Cut only: ground below
    /// the ramp is left as it is. The earthwork cap still measures against the
    /// ground before roads, so a cut past the terrain limit is refused as any other.
    /// Null when no crossing moved an end.
    /// </summary>
    internal static System.Func<Vector2, float>? StripGround(List<RoadCrossing> crossings, float width)
    {
        var world = GenerationWorld;
        float H(Vector2 q) => GroundBeforeRoads(q.x, q.y, world);
        var strips = new List<(Vector2 a, Vector2 b, float ha, float hb)>();
        foreach (var c in crossings)
        {
            if (c.FromLand is Vector2 f) strips.Add((f, c.FromBank, H(f), H(c.FromBank)));
            if (c.ToLand is Vector2 t) strips.Add((c.ToBank, t, H(c.ToBank), H(t)));
        }
        if (strips.Count == 0) return null;
        float reach = RoadLocationProtection.Clearance(width);
        return q =>
        {
            float g = H(q);
            foreach (var (a, b, ha, hb) in strips)
            {
                Vector2 ab = b - a;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-4f) continue;
                float t = Vector2.Dot(q - a, ab) / len2;
                if (t < 0f || t > 1f || Vector2.Distance(q, a + ab * t) > reach) continue;
                g = Mathf.Min(g, Mathf.Lerp(ha, hb, t));
            }
            return g;
        };
    }


    /// <summary>
    /// A road's own stub is dropped where it merges into a road already built
    /// within <see cref="MergeReach"/> of its end: two roads leaving one place
    /// the same way made two branches a few metres apart that joined just
    /// after, and the road now starts at the junction. A road heading another
    /// way never merges that soon and keeps its own branch, so a location can
    /// still have several where the network heads different directions. Works
    /// on snapped waypoints, so only with <see cref="RoadSnap"/>.
    /// A stub it drops at a Location already reached (any Location, the island's
    /// start too) is a duplicate of the way in already serving it, never built
    /// (PlanCandidate): the road starts at the junction. Joining a way in there
    /// (LocationWaysIn.OnAWayIn), refused so it is refused, and with its other end
    /// reached too the whole road is a duplicate, dropped. A road from the far side
    /// that joins no road within this reach keeps its own way in.
    /// </summary>
    internal static List<Vector2>? DropStubs(List<Vector2>? path, RoadRules rules, bool startReached = true, bool endReached = true)
    {
        if (path == null || !StubsDroppable(path, rules)) return path;
        // Only a location another road already reaches loses this road's stub:
        // cutting the stub of a location nothing else reaches would cut its only
        // access.
        Vector2? firstOn = null, lastOn = null;
        int first = startReached ? StubJoin(path, +1, out firstOn) : -1, last = endReached ? StubJoin(path, -1, out lastOn) : -1;
        if (first < 0 && last < 0) return path;
        int from = first < 0 ? 0 : first, to = last < 0 ? path.Count - 1 : last;
        if (to - from < 1) return path;
        var kept = path.GetRange(from, to - from + 1);
        if (firstOn is Vector2 fo && Vector2.Distance(fo, kept[0]) > 0.5f) kept.Insert(0, fo);
        if (lastOn is Vector2 lo && Vector2.Distance(lo, kept[kept.Count - 1]) > 0.5f) kept.Add(lo);
        return kept;
    }

    /// <summary>Whether <see cref="DropStubs"/> may drop a stub of <paramref name="path"/> at all: snapped waypoints
    /// (<see cref="RoadSnap"/>), a stub and more, and a network to merge into.</summary>
    private static bool StubsDroppable(List<Vector2>? path, RoadRules rules) =>
        path != null && rules.RoadSnap > 0f && path.Count >= 3 && RoadSpatialGrid.IsInitialized;

    /// <summary>Where the stub from one end of <paramref name="path"/> (<paramref name="step"/> +1 its start, -1 its end) meets
    /// road already built, as <see cref="DropStubs"/> drops it: the first waypoint on a road within <see cref="MergeReach"/>
    /// (<see cref="MergeWithin"/>), else where it branches off a trunk it runs alongside (<see cref="TrunkBranch"/>, the trunk's
    /// point there in <paramref name="onTrunk"/>); -1 where it meets none.</summary>
    private static int StubJoin(List<Vector2> path, int step, out Vector2? onTrunk)
    {
        onTrunk = null;
        int at = MergeWithin(path, step);
        if (at >= 0) return at;
        if (TrunkBranch(path, step, out Vector2 q) is int branch && branch >= 0) { onTrunk = q; return branch; }
        return -1;
    }

    /// <summary>Where <paramref name="path"/>'s stub at its start (<paramref name="atStart"/>) or end meets road already built,
    /// the junction <see cref="DropStubs"/> would start it at were that end reached (<see cref="StubJoin"/>); null where it meets
    /// none within the stub's reach. The one owner of whether a road meets the network straight away from its end.</summary>
    internal static Vector2? StubJunction(List<Vector2> path, bool atStart, RoadRules rules) =>
        StubsDroppable(path, rules) && StubJoin(path, atStart ? +1 : -1, out Vector2? onTrunk) is int at && at >= 0 ? onTrunk ?? path[at] : null;

    /// <summary>How far along a road from its end it may merge into road already built and have its own stub dropped
    /// (<see cref="DropStubs"/>): named for its job, so StructureEnds.StubLength is the one shortest-road number (D6).</summary>
    public const float MergeReach = 80f;

    /// <summary>The first waypoint from one end that lies on a road already
    /// built, within <see cref="MergeReach"/> along the path; -1 if none, or
    /// if the end itself is on a road.</summary>
    private static int MergeWithin(List<Vector2> path, int step)
    {
        int start = step > 0 ? 0 : path.Count - 1;
        if (RoadSpatialGrid.TryGetRoadWithin(path[start], RoadBeside.OnRoad, out _)) return -1;
        float along = 0f;
        for (int i = start + step; i >= 0 && i < path.Count; i += step)
        {
            along += Vector2.Distance(path[i - step], path[i]);
            if (along > MergeReach) return -1;
            if (RoadSpatialGrid.TryGetRoadWithin(path[i], RoadBeside.OnRoad, out _)) return i;
        }
        return -1;
    }

    /// <summary>How far in from a location a road may branch off a trunk serving it.</summary>
    public const float TrunkReach = 120f;
    /// <summary>The trunk must come alongside within this far of the location.</summary>
    public const float TrunkNear = 30f;

    /// <summary>
    /// Where a road, near its <paramref name="step"/> end at a location another road already serves,
    /// runs within that road's terrain reach (the band RoadSpatialGrid.HoldToNetwork holds to its
    /// height) without touching it: the waypoint furthest from the location, along that stretch, where
    /// the other road stands within <see cref="RoadPathfinder.JunctionStep"/> of the ground, and the
    /// road point there (<paramref name="onTrunk"/>); else -1. The road then ends on the trunk there,
    /// at grade, instead of running beside it to the location at another height: two roads leaving one
    /// place side by side were the largest junction earthworks (so they share a trunk).
    /// </summary>
    private static int TrunkBranch(List<Vector2> path, int step, out Vector2 onTrunk)
    {
        onTrunk = default;
        var world = GenerationWorld;
        float junctionStep = Finder?.JunctionStep ?? 0f;
        if (junctionStep <= 0f || world == null) return -1;
        float band = RoadProfile.Footprint(RoadConstants.RoadWidth);
        int start = step > 0 ? 0 : path.Count - 1, best = -1;
        bool alongside = false;
        float along = 0f;
        for (int i = start; i >= 0 && i < path.Count; i += step)
        {
            if (i != start) along += Vector2.Distance(path[i - step], path[i]);
            if (along > TrunkReach) break;
            if (RoadSpatialGrid.TryGetRoadHeightWithin(path[i], band, out float h))
            {
                if (!alongside && along > TrunkNear) break;
                alongside = true;
                if (i != start && FloatBits.Abs(h - RoadSpatialGrid.JunctionGround(path[i], world)) <= junctionStep
                    && RoadSpatialGrid.TryGetRoadWithin(path[i], band, out Vector2 q)) { best = i; onTrunk = q; }
            }
            else if (alongside) break;
        }
        return best;
    }

    /// <summary>A road's ends pulled back to road ground: the trim at a location's
    /// edge can fall in a river, and the road then ended in the water.</summary>
    internal static List<Vector2>? TrimWetEnds(List<Vector2>? path)
    {
        if (path == null || path.Count < 2) return path;
        var world = GenerationWorld;
        int from = 0, to = path.Count - 1;
        while (from < to && !RoadCrossingDetector.IsRoadGround(path[from], world)) from++;
        while (to > from && !RoadCrossingDetector.IsRoadGround(path[to], world)) to--;
        if (from == 0 && to == path.Count - 1) return path;
        return to - from >= 1 ? path.GetRange(from, to - from + 1) : null;
    }

    /// <summary>A crossing with a deck (BridgeStructures.HasDeck) whose bank has no planned road piece starting or ending at it
    /// (nor a deck-row staircase leaving it directly where the end was met for one, RoadCrossing.FromRowStairs / ToRowStairs).</summary>
    private static bool DanglingBridge(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings,
        Vector2 roadStart, Vector2 roadEnd, out RoadCrossing dangling, RoadRules rules, IReadOnlyList<RoadStairSpan>? stairs = null)
    {
        // A bank at the road's own start or end is the location itself (a road that starts
        // on its bridge): only a bank in between needs road.
        bool AtRoadEnd(Vector2 bank) => Vector2.Distance(bank, roadStart) < 8f || Vector2.Distance(bank, roadEnd) < 8f;
        bool HasRowStairs(StructureEnds.End end) => end.IsSet && stairs != null
            && stairs.Any(st => st.DeckTop is { } dt && Vector2.Distance(dt.Edge, end.Edge) <= 0.5f);
        dangling = null!;
        foreach (var c in crossings)
        {
            if (!BridgeStructures.HasDeck(c)) continue;
            bool from = false, to = false;
            // The road ends at a bank, or where the one owner meets the bridge's end (StructureEnds: its stairs' foot).
            var (near, far) = MeetsTheRoad(c, rules) ? BridgeStructures.Ends(c, GenerationWorld, rules) : default;
            foreach (var plan in plans)
            {
                if (plan.Points.Count == 0) continue;
                Vector2 a = plan.Points[0], b = plan.Points[plan.Points.Count - 1];
                from |= Vector2.Distance(a, c.FromBank) < 3f || Vector2.Distance(b, c.FromBank) < 3f
                    || (near.IsSet && (Vector2.Distance(a, near.Joint) < 1f || Vector2.Distance(b, near.Joint) < 1f));
                to |= Vector2.Distance(a, c.ToBank) < 3f || Vector2.Distance(b, c.ToBank) < 3f
                    || (far.IsSet && (Vector2.Distance(a, far.Joint) < 1f || Vector2.Distance(b, far.Joint) < 1f));
            }
            from |= AtRoadEnd(c.FromBank) || (c.FromRowStairs && HasRowStairs(near));
            to |= AtRoadEnd(c.ToBank) || (c.ToRowStairs && HasRowStairs(far));
            if (!from || !to) { dangling = c; return true; }
        }
        return false;
    }

    internal const float CorridorAngle = RoadRide.Angle;
    internal const float CorridorHeight = 3f;
    internal const float CorridorRun = 12f;

    /// <summary>Why a planned road may not meet the network as it would: it crosses another road (<see cref="CrossesNetwork"/>;
    /// it meets one at a junction, at its ends or along a stretch it shares, or it is not built, even if that rejects a POI), or it runs beside one at its height (<see cref="BraidsNetwork"/>;
    /// where its search did not put it on the other road it braids beside it: roads at 3354,6308 and -5487,5808 were a
    /// mess), or it runs on or under a staircase's flight laid before it (<see cref="RoadStairRuns.OnALaidFlight"/>: it meets
    /// a staircase only at its foot or top, straight on). Null where it does none of these; <paramref name="at"/>: where. The
    /// one test of a road against the network it meets, for the road, its earthwork re-routes and the ways onto a placed
    /// location's landing.</summary>
    internal static string? MeetingRefusal(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at, RoadRules rules) => MeetingRefusal(plans, out at, out _, landOnFlight: false, rules);

    /// <summary>
    /// <see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2)"/>; with <paramref name="landOnFlight"/>, a road
    /// on or under a staircase's flight is not refused where a landing level with the row it reaches fits
    /// (RoadStairRuns.LandingOnto, its fill within the earthwork cap): <paramref name="landed"/>, which the road is then laid
    /// with (<see cref="LandOnTheFlight"/>). It meets the foot straight on, else it lands on the row it reaches, else it is
    /// refused. Only the road itself is laid with one: its re-routes and its ways onto a location's landing are refused as before.
    /// <paramref name="laidWith"/>: the landing the road was already laid with (<see cref="LandOnTheFlight"/>, as
    /// <see cref="RoadRefusal"/> reads the road as finished): the flight it lands on is met by it, as this found.
    /// </summary>
    internal static string? MeetingRefusal(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at, out RoadStairRuns.FlightLanding? landed, bool landOnFlight,
        RoadRules rules, RoadStairRuns.FlightLanding? laidWith = null)
    {
#if ROADS_TESTS
        t_meetingsAsked++;
#endif
        at = default;
        landed = null;
        if (CrossesNetwork(plans, out at)) return "crosses another road";
        if (BraidsNetwork(plans, out at)) return "runs beside another road";
        if (MeetsOverCap(plans, out at, rules)) return JunctionOverCapRefusal;
        if (laidWith != null) { at = default; return null; }
        var (points, heights, _) = Flatten(plans);
        if (!RoadStairRuns.OnALaidFlight(points, heights, out at, GenerationWorld, rules)) return null;
        var widths = new List<float>(points.Count);
        foreach (RoadSpatialGrid.PlannedPath plan in plans) for (int i = 0; i < plan.Points.Count; i++) widths.Add(plan.WidthAt(i));
        if (landOnFlight && RoadStairRuns.LandingOnto(points, heights, widths, (x, z) => GroundBeforeRoads(x, z, GenerationWorld),
                GroundBeforeRoads(GenerationWorld), rules.EarthworkLimit, rules) is RoadStairRuns.FlightLanding fits)
        {
            landed = fits;
            return null;
        }
        if (RoadsLog)
            Log.LogDebug(FormattableString.Invariant($"[STAIRS] road under a staircase's flight at ({at.x:F1}, {at.y:F1}) refused: {(!landOnFlight ? "no landing asked (road laid without one)" : RoadStairRuns.Reasons.Count == 0 ? "no flight row to land on" : string.Join("; ", RoadStairRuns.Reasons.OrderBy(r => r, StringComparer.Ordinal)))}"));
        return OnAFlightRefusal;
    }

    /// <summary>Why a road that meets the network on a stretch steeper than the grade cap is refused (<see cref="MeetsOverCap"/>).</summary>
    internal const string JunctionOverCapRefusal = "meets another road on a stretch over the grade cap";

    /// <summary>Whether an end of a piece of <paramref name="plans"/>, or of what of them is stored as the road's own
    /// (RoadRide.Own: where it comes onto another road it rides and where it leaves it), meets a road already laid (within the
    /// reach a road's end takes that road's height at, RoadSpatialGrid.JoinReach) where the network is past the grade cap
    /// across the junction (RoadPathfinder.MeetsWithinCap): on another road's pitch. A road that rides another from its
    /// location and leaves it mid-pitch makes its junction where it leaves, not at its plan's end. <paramref name="at"/>: the network
    /// point it meets.</summary>
    private static bool MeetsOverCap(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at, RoadRules rules)
    {
        at = default;
        foreach (RoadSpatialGrid.PlannedPath plan in plans.Concat(RoadRide.Own(plans, out _)))
        {
            if (plan.FollowTerrain || plan.Points.Count < 2) continue;
            float reach = RoadSpatialGrid.JoinReach(plan.Width);
            foreach (Vector2 end in new[] { plan.Points[0], plan.Points[plan.Points.Count - 1] })
                if (RoadSpatialGrid.TryGetRoadWithin(end, reach, out Vector2 met) && !RoadPathfinder.MeetsWithinCap(met, rules))
                { at = met; return true; }
        }
        return false;
    }

    /// <summary>
    /// Why a way onto a placed location's landing from the road's end at <paramref name="end"/> (a road or a staircase) may not
    /// meet the road and the network as it would (<see cref="PlanEntry"/>), or null: a staircase that doubles back beside its
    /// own road (<see cref="DoublesBackBesideItsRoad"/>), and, with <paramref name="network"/>, the road with it against the
    /// network (<see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2)"/>).
    /// </summary>
    /// <param name="own">The road's own earlier stretch (<see cref="OwnRoadOf"/>), built once for every candidate way from the
    /// same road; built here where not given.</param>
    internal static string? EntryMeetingRefusal(bool atStart, List<RoadSpatialGrid.PlannedPath> plans, Vector2 end,
        RoadSpatialGrid.PlannedPath? road, RoadStairSpan? span, bool network, RoadRules rules, Lazy<OwnRoad?>? own = null)
    {
        var all = WithEntry(atStart, plans, end, road, span);
        if (span != null && all.Count > plans.Count
            && DoublesBackBesideItsRoad((own ?? new Lazy<OwnRoad?>(() => OwnRoadOf(plans, atStart), false)).Value, all[atStart ? 0 : all.Count - 1], out Vector2 back))
            return FormattableString.Invariant($"{DoublesBackRefusal} at ({back.x:F1}, {back.y:F1})");
        return network && MeetingRefusal(all, out Vector2 at, rules) is string meeting ? FormattableString.Invariant($"{meeting} at ({at.x:F1}, {at.y:F1})") : null;
    }

    /// <summary>The refusal of a way onto a landing that doubles back beside its own road (<see cref="DoublesBackBesideItsRoad"/>).</summary>
    internal const string DoublesBackRefusal = "doubles back beside its own road";

    /// <summary>
    /// Whether a way onto a placed location's landing (<paramref name="entry"/>, on the road's end at the location: its start where
    /// <paramref name="atStart"/>) ends beside the road's own earlier stretch at that road's height, as a road beside a road
    /// is judged (<see cref="RoadBeside"/>: within its reach across, within its height), away from the junction where the
    /// two meet (<see cref="JunctionEnd"/> back along the road from its end). The road was already at that height there: the
    /// staircase climbed or came down to it beside itself (a road coming in level with a landing, down a dip to its end, and
    /// a staircase from there doubling back up beside it onto the landing, its top a few metres from the road at the road's
    /// height), and is laid from further back along the road instead. A staircase that doubles back to end well above or
    /// below its road is not beside it. The network's roads are <see cref="BraidsNetwork"/>'s.
    /// </summary>
    internal static bool DoublesBackBesideItsRoad(OwnRoad? own, RoadSpatialGrid.PlannedPath entry, out Vector2 at)
    {
        at = default;
        if (own == null || entry.Points.Count == 0) return false;
        // Where it ends: its end away from the road's.
        int first = 0, last = entry.Points.Count - 1;
        int far = Vector2.Distance(entry.Points[first], own.End) >= Vector2.Distance(entry.Points[last], own.End) ? first : last;
        if (!own.Lines.Nearest(entry.Points[far], RoadBeside.Current, out _, height: entry.Heights[far], heightTolerance: RoadBeside.Height)) return false;
        at = entry.Points[far];
        return true;
    }

    /// <summary>A road's own line short of its end at a location (<see cref="DoublesBackBesideItsRoad"/>), and that end.</summary>
    internal sealed class OwnRoad
    {
        internal readonly RoadRide.Lines Lines;
        internal readonly Vector2 End;
        internal OwnRoad(RoadRide.Lines lines, Vector2 end) { Lines = lines; End = end; }
    }

    /// <summary>The road <paramref name="plans"/>' own line, its junction with the way onto the landing at its end (its
    /// start where <paramref name="atStart"/>) left out (<see cref="JunctionEnd"/>); null where nothing is left.</summary>
    internal static OwnRoad? OwnRoadOf(List<RoadSpatialGrid.PlannedPath> plans, bool atStart)
    {
        var (points, heights, along) = Flatten(plans);
        if (points.Count < 2) return null;
        float total = along[points.Count - 1];
        var ownPoints = new List<Vector2>();
        var ownHeights = new List<float>();
        for (int i = 0; i < points.Count; i++)
            if ((atStart ? along[i] : total - along[i]) >= JunctionEnd) { ownPoints.Add(points[i]); ownHeights.Add(heights[i]); }
        if (ownPoints.Count == 0) return null;
        RoadRide.Lines lines = RoadRide.Around(Array.Empty<Vector2>(), 0f);
        lines.AddRoad(ownPoints, ownHeights);
        return new OwnRoad(lines, points[atStart ? 0 : points.Count - 1]);
    }

    /// <summary>A road laid with a landing onto a staircase's lower stairs (<see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2, out RoadStairRuns.FlightLanding?, bool)"/>):
    /// its heights levelled over the landing, as the landing found them.</summary>
    internal static void LandOnTheFlight(List<RoadSpatialGrid.PlannedPath> plans, RoadStairRuns.FlightLanding landing)
    {
        int k = 0;
        foreach (RoadSpatialGrid.PlannedPath plan in plans)
            for (int i = 0; i < plan.Heights.Count; i++) plan.Heights[i] = landing.Heights[k++];
    }

    /// <summary>The refusal of a road that runs on or under a staircase's flight (<see cref="MeetingRefusal"/>).</summary>
    internal const string OnAFlightRefusal = "runs under a staircase's flight";

    /// <summary>A stretch of a road this long or longer running on another road shares it (a trunk both walk); shorter, it
    /// passes through.</summary>
    public const float SharedRun = 12f;
    /// <summary>A road's own ends meet the network within this of them: a junction, not a crossing.</summary>
    public const float JunctionEnd = 6f;

    /// <summary>A road's planned pieces end to end: their points, heights, and how far along the road each point lies.</summary>
    private static (List<Vector2> points, List<float> heights, float[] along) Flatten(List<RoadSpatialGrid.PlannedPath> plans)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        foreach (RoadSpatialGrid.PlannedPath plan in plans) { points.AddRange(plan.Points); heights.AddRange(plan.Heights); }
        var along = new float[points.Count];
        for (int i = 1; i < points.Count; i++) along[i] = along[i - 1] + Vector2.Distance(points[i - 1], points[i]);
        return (points, heights, along);
    }

    /// <summary>
    /// Whether a planned road passes through another already built: away from its own ends, a stretch on that road
    /// shorter than <see cref="SharedRun"/>, or one as long not within a step of it all along (StairLayout.Walkable), that comes
    /// in on one side of it and leaves on the other (an X at grade, or one road over or under another). A road may still meet the network at its ends (a T or Y) and share a trunk along a
    /// longer stretch. <paramref name="at"/>: where.
    /// </summary>
    internal static bool CrossesNetwork(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at)
    {
        at = default;
        if (!RoadSpatialGrid.IsInitialized) return false;
        var (points, heights, along) = Flatten(plans);
        if (points.Count < 3) return false;
        float total = along[points.Count - 1], touch = RoadConstants.RoadWidth * 0.5f;
        // The network's line (RoadRide): a crossing's or a staircase's line is road too, so a road through a structure's gap
        // in another road crosses it as it crosses the road.
        using RoadRide.Lease lease = RoadRide.RentAround(points, RoadRide.Reach);
        RoadRide.Lines lines = lease.Lines;
        // Only where every touching point meets the other road within a walker's step of its surface is a long touch a trunk the
        // two share. A road touching another for as long at another height anywhere along it (a shallow X, one road over or
        // under the other, a stretch of it apart) shares nothing there and is judged as a crossing.
        int k = 0;
        while (k < points.Count)
        {
            if (!lines.Nearest(points[k], touch, out _)) { k++; continue; }
            int first = k;
            while (k + 1 < points.Count && lines.Nearest(points[k + 1], touch, out _)) k++;
            int last = k++;
            if (along[first] < JunctionEnd || total - along[last] < JunctionEnd) continue;
            if (along[last] - along[first] >= SharedRun && WalkableAll(lines, points, heights, first, last, touch)) continue;
            // The other road's line here: its heading at the middle of the touch (RoadRide: from its road points 1.5-4 m
            // apart, never a staircase's cut-only points, which near a staircase's end turned the line).
            Vector2 mid = points[(first + last) / 2];
            if (!lines.Nearest(mid, 4f, out RoadRide.Hit line) || !line.HasHeading) continue;
            Vector2 centre = line.At, dir = line.Dir, normal = new Vector2(-dir.y, dir.x);
            // Its own points a few metres before and after the touch, either side of the other road's line.
            int before = first, after = last;
            while (before > 0 && along[first] - along[before] < 4f) before--;
            while (after < points.Count - 1 && along[after] - along[last] < 4f) after++;
            float sideIn = Vector2.Dot(points[before] - centre, normal), sideOut = Vector2.Dot(points[after] - centre, normal);
            if (FloatBits.Abs(sideIn) > touch && FloatBits.Abs(sideOut) > touch && (sideIn > 0f) != (sideOut > 0f))
            {
                at = mid;
                return true;
            }
        }
        return false;
    }


    /// <summary>Whether every point from <paramref name="first"/> to <paramref name="last"/> meets the other road it touches
    /// within a walker's step of its surface (StairLayout.Walkable, the walk verdict; <see cref="CrossesNetwork"/>): a stretch the
    /// two share, walked from one onto the other anywhere along it.</summary>
    private static bool WalkableAll(RoadRide.Lines lines, List<Vector2> points, List<float> heights, int first, int last, float touch)
    {
        for (int i = first; i <= last; i++)
            if (!lines.Nearest(points[i], touch, out _, height: heights[i], walk: true)) return false;
        return true;
    }

    /// <summary>Where each of a planned road's points (<paramref name="points"/> at <paramref name="heights"/>, its pieces end to end)
    /// stands against the network: where it rides it (RoadRide: within a road's width, its way, at its height) it is on the
    /// other road, the trunk the two share, whose road it then stores none of; beside it is past that, within RoadBeside's
    /// reach and height (<see cref="RoadBeside.At"/>); else off. The one reading of a road against the network that
    /// <see cref="BraidsNetwork"/> judges a run beside it by and a join's first meeting with it is read by (<see cref="PassesTheNetwork"/>).</summary>
    internal static RoadBeside.Place[] NetworkPlaces(List<Vector2> points, List<float> heights)
    {
        using RoadRide.Lease lease = RoadRide.RentAround(points, RoadBeside.Current);
        RoadRide.Lines lines = lease.Lines;
        bool[] rides = RoadRide.Rides(lines, points, heights);
        var place = new RoadBeside.Place[points.Count];
        for (int i = 0; i < points.Count; i++) place[i] = rides[i] ? RoadBeside.Place.On : RoadBeside.At(lines, points[i], heights[i]);
        return place;
    }

    /// <summary>
    /// Whether a planned road runs beside another already built, at its height, for longer than the cap
    /// (<see cref="RoadBeside"/>: within its reach across and its height, off the other road), away from its own ends
    /// (<see cref="JunctionEnd"/>: its junctions). A lens (off the other road and back onto it), a duplicate (beside it all
    /// the way) and a road that comes in beside the trunk and ends on it, or starts on it and runs out beside it (a Y at its
    /// own end), are judged alike, by how long they run beside it (the length is capped like every
    /// other parallel check; such a Y once passed however long it ran beside the trunk). A road that shares a trunk
    /// along its middle and comes onto it or leaves it there (onto a shared bridge and off again) is not judged here: its run beside the trunk is the fork where two roads part.
    /// </summary>
    internal static bool BraidsNetwork(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at)
    {
        at = default;
        if (!RoadSpatialGrid.IsInitialized) return false;
        var (points, heights, along) = Flatten(plans);
        if (points.Count < 3) return false;
        float total = along[points.Count - 1];
        RoadBeside.Place[] place = NetworkPlaces(points, heights);
        // Whether the road is on the other road from point i to its end (step +1) or from its start to i (step -1), its
        // junction's mouth aside.
        bool OnToItsEnd(int i, int step)
        {
            for (int j = i; j >= 0 && j < points.Count; j += step)
                if (place[j] != RoadBeside.Place.On && (step > 0 ? total - along[j] : along[j]) >= JunctionEnd) return false;
            return true;
        }
        int k = 0;
        while (k < points.Count)
        {
            if (place[k] != RoadBeside.Place.Beside) { k++; continue; }
            int first = k;
            while (k + 1 < points.Count && place[k + 1] == RoadBeside.Place.Beside) k++;
            int last = k++;
            bool fromTrunk = first > 0 && place[first - 1] == RoadBeside.Place.On, toTrunk = last + 1 < points.Count && place[last + 1] == RoadBeside.Place.On;
            // A fork off a trunk shared along the road's middle: not judged (see the summary).
            if (fromTrunk != toTrunk && !(toTrunk ? OnToItsEnd(last + 1, +1) : OnToItsEnd(first - 1, -1))) continue;
            // Its own ends left out: the stretch between them.
            while (first <= last && along[first] < JunctionEnd) first++;
            while (last >= first && total - along[last] < JunctionEnd) last--;
            if (first <= last && RoadBeside.TooLong(along[last] - along[first])) { at = points[first]; return true; }
        }
        return false;
    }

    /// <summary>Where <see cref="SnapToNetwork"/> moves one waypoint onto the network's line (its first stage): the nearest road
    /// within the rules' <see cref="RoadRules.RoadSnap"/>, or a structure's line nearer still only about the ground's height
    /// there, the ground before roads (never a flight or deck far over or under the waypoint); never onto a cell a structure
    /// closes to a road. False where the waypoint stays.</summary>
    internal static bool SnapsOnto(RoadRide.Lines lines, Vector2 p, RoadRules rules, out Vector2 onto)
    {
        onto = p;
        bool road = lines.Nearest(p, rules.RoadSnap, out RoadRide.Hit onRoad, structures: false);
        if (GenerationWorld != null && lines.Nearest(p, road ? onRoad.Distance : rules.RoadSnap, out RoadRide.Hit onDeck, height: GroundBeforeRoads(p.x, p.y, GenerationWorld),
                heightTolerance: RoadRide.StructureHeight, roads: false))
        { onRoad = onDeck; road = true; }
        if (!road || RoadPathfinder.ClosedToARoad(onRoad.At)) return false;
        onto = onRoad.At;
        return true;
    }

    /// <summary>One point where <see cref="SnapToNetwork"/> would move a waypoint there (<see cref="SnapsOnto"/>) with the
    /// rules' snap; the point itself where it would stay or no snap is set.</summary>
    internal static Vector2 Snapped(Vector2 p, RoadRules rules)
    {
        if (rules.RoadSnap <= 0f || !RoadSpatialGrid.IsInitialized) return p;
        using RoadRide.Lease lease = RoadRide.RentAround(p, Mathf.Max(rules.RoadSnap, rules.CorridorSnap * 1.5f));
        return SnapsOnto(lease.Lines, p, rules, out Vector2 onto) ? onto : p;
    }

    /// <summary>Waypoints moved onto the network's line nearby. A held waypoint (<paramref name="held"/>: a structure's end
    /// the road was brought to) stays where it is and in the path, neither snapped nor eased toward a corridor.
    /// <paramref name="moves"/>, where given: each waypoint the snap moved and the point of the snapped path it became (one
    /// dropped beside another, that one).</summary>
    internal static List<Vector2>? SnapToNetwork(List<Vector2>? path, RoadRules rules, float? width = null, System.Func<Vector2, bool>? held = null,
        RoadLocationProtection.Targets locations = default, List<(Vector2 from, Vector2 to)>? moves = null)
    {
        if (path == null || rules.RoadSnap <= 0f || path.Count < 3 || !RoadSpatialGrid.IsInitialized) return path;
        var moved = new Vector2[path.Count];
        var fixedPoint = new bool[path.Count];
        var keep = new bool[path.Count];
        for (int i = 0; i < path.Count; i++) { moved[i] = path[i]; keep[i] = held != null && held(path[i]); }
        // Onto the network's line (RoadRide): a crossing's or a staircase's line too, so a road coming along another over
        // its bridge or ford snaps onto the deck's line, not to the banks either side of the gap. Never onto a cell a structure
        // closes to its search (RoadPathfinder.ClosedToARoad: a location's approach no road climbed, a viaduct's deck the road
        // does not jump), which it went beside.
        using RoadRide.Lease lease = RoadRide.RentAround(path, Mathf.Max(rules.RoadSnap, rules.CorridorSnap * 1.5f));
        RoadRide.Lines lines = lease.Lines;
        for (int i = 1; i < path.Count - 1; i++)
        {
            if (keep[i]) { fixedPoint[i] = true; continue; }
            if (SnapsOnto(lines, path[i], rules, out Vector2 onto)) { moved[i] = onto; fixedPoint[i] = true; }
        }
        if (rules.CorridorOn && GenerationWorld != null)
        {
            // The nearest of the network's line within the corridor's reach heading this way, at about this ground's height.
            var corridor = new Vector2?[path.Count];
            for (int i = 1; i < path.Count - 1; i++)
                if (!fixedPoint[i] && lines.Nearest(path[i], rules.CorridorSnap, out RoadRide.Hit same, path[i + 1] - path[i - 1],
                        GroundBeforeRoads(path[i].x, path[i].y, GenerationWorld), CorridorHeight, paintOnly: false)
                    && !RoadPathfinder.ClosedToARoad(same.At))
                    corridor[i] = same.At;
            int a = 1;
            while (a < path.Count - 1)
            {
                if (corridor[a] == null) { a++; continue; }
                int b = a;
                while (b + 1 < path.Count - 1 && (corridor[b + 1] != null || fixedPoint[b + 1])) b++;
                float run = 0f;
                for (int k = a; k < b; k++) run += Vector2.Distance(path[k], path[k + 1]);
                if (run >= CorridorRun)
                {
                    for (int k = a; k <= b; k++) if (corridor[k] is Vector2 q) moved[k] = q;
                    if (a - 1 > 0 && !fixedPoint[a - 1] && lines.Nearest(path[a - 1], rules.CorridorSnap * 1.5f, out RoadRide.Hit qa)
                        && Vector2.Lerp(path[a - 1], qa.At, 0.5f) is var ea && !RoadPathfinder.ClosedToARoad(ea))
                        moved[a - 1] = ea;
                    if (b + 1 < path.Count - 1 && !fixedPoint[b + 1] && lines.Nearest(path[b + 1], rules.CorridorSnap * 1.5f, out RoadRide.Hit qb)
                        && Vector2.Lerp(path[b + 1], qb.At, 0.5f) is var eb && !RoadPathfinder.ClosedToARoad(eb))
                        moved[b + 1] = eb;
                    System.Threading.Interlocked.Add(ref m_corridorSnapped, b - a + 1);
                }
                a = b + 1;
            }
        }
        // A river jump the search priced (a leg over river water, RoadCrossingDetector.SegmentCrossesRiver: the detector's own
        // test of a crossing on a path) is never made longer by the snap: where moving its banks would lengthen it, both stay
        // where the search put them, so the crossing is built at the length the search priced and judged by the one ford cap
        // (RoadCrossingDetector.WithinFordCap) with no slack. Its banks also stay in the path: a waypoint snapped next to one
        // never stands in for it. Only legs a move reaches are read (a leg whose end moved, or the one beyond a moved waypoint).
        var bank = new bool[path.Count];
        var world = GenerationWorld;
        if (world != null)
            for (int i = 0; i + 1 < path.Count; i++)
            {
                bool touched = false;
                for (int k = Mathf.Max(0, i - 1); k <= Mathf.Min(path.Count - 1, i + 2) && !touched; k++) touched = moved[k] != path[k];
                if (!touched || !RoadCrossingDetector.SegmentCrossesRiver(path[i], path[i + 1], world)) continue;
                bank[i] = bank[i + 1] = true;
                if (Vector2.Distance(moved[i], moved[i + 1]) > Vector2.Distance(path[i], path[i + 1]))
                    (moved[i], moved[i + 1]) = (path[i], path[i + 1]);
            }
        var result = new List<Vector2>(path.Count) { path[0] };
        var became = new int[path.Count];
        bool lastKept = true;
        for (int i = 1; i < path.Count - 1; i++)
        {
            bool stays = keep[i] || bank[i];
            bool near = Vector2.Distance(result[result.Count - 1], moved[i]) <= 0.5f;
            if (!near) { result.Add(moved[i]); lastKept = stays; }
            // A held waypoint or a river jump's bank takes the location of a snapped one it landed on.
            else if (stays && !lastKept) { result[result.Count - 1] = moved[i]; lastKept = true; }
            became[i] = result.Count - 1;
        }
        result.Add(path[path.Count - 1]);
        became[path.Count - 1] = result.Count - 1;
        // Snapping is cosmetic. Its new connecting legs have not been checked
        // by the route search, so keep the original path when the merge cuts
        // a protected location. Before trimming, the route's own locations'
        // footprints (locations) are crossed only as its departure and arrival,
        // just as during the search (RoadLocationProtection.BlocksRoute).
        // Nor where it enters a zone the network goes round (NetworkCutoff.AvoidsSegment, the search's own rule).
        float clearance = RoadLocationProtection.Clearance(width ?? RoadConstants.RoadWidth);
        for (int i = 1; i < result.Count; i++)
            if (NetworkGround.BlocksRoute(result[i - 1], result[i], clearance, locations, path[0], path[path.Count - 1]))
                return path;
        if (moves != null)
            for (int i = 0; i < path.Count; i++)
                if (result[became[i]] != path[i]) moves.Add((path[i], result[became[i]]));
        return result;
    }

    private static int m_corridorSnapped;
    /// <summary>Second roads at a location already served, duplicates of its way in (<see cref="DuplicateWhole"/>): dropped whole on
    /// the same side (<see cref="ReEndOnAWayIn"/>) and joining it straight away (<see cref="PlanStop.Duplicate"/>); on the same side,
    /// their other end not reached, searched again from that way's road, and those still refused so.</summary>
    private static int m_sameSideDropped, m_joiningDropped, m_sameSideFromItsRoad, m_sameSideFromItsRoadRefused;
    /// <summary>Second roads kept at a placed Location's ring beside the road already serving it (<see cref="KeptAtItsRingBesideItsRoad"/>):
    /// dropped (their other end reached too), searched again from that road, and those still refused so.</summary>
    private static int m_ringKeptDropped, m_ringKeptFromItsRoad, m_ringKeptFromItsRoadRefused;
    /// <summary>Second roads kept at a placed Location's ring meeting the road serving it farther than straight away (<see cref="Refusal.Farther"/>):
    /// searched again from that road and built so, and those refused so that kept their own way in.</summary>
    private static int m_ringFartherFromItsRoad, m_ringFartherKept;
    /// <summary>The last resort (RoadPitches.AsLastResort): destinations tried once more (RouteIsland) and those reached so;
    /// Mistlands viaducts' ends planned once more (PlanCandidate) and those planned so.</summary>
    private static int m_lastResortDestinations, m_lastResortReached, m_viaductEndsTriedAgain, m_viaductEndsPlanned;
    private static int m_junctionFills;
    private static int m_chainsShared;

    /// <summary>
    /// One refusal of a road as planned (<see cref="RoadRefusal"/>): the reason it is counted and logged by
    /// (<see cref="Reason"/>, RoadSpatialGrid.LastRefusal's), what an operator is told (<see cref="Said"/>: the reason with
    /// what it is refused for), where (<see cref="At"/>), the points generation records it at (<see cref="Marks"/>, for
    /// RefusedAtABandedEnd), and the roads log's tag it is said under (<see cref="Tag"/>: a staircase's, the keep-clear's, or
    /// none for a debug line).
    /// </summary>
    internal sealed class Refusal
    {
        public readonly string Reason, Said;
        public readonly Vector2 At;
        public readonly Vector2[] Marks;
        public string? Tag;
        /// <summary>The zones the network goes round that the road writes into (<see cref="ProtectedZoneRefusal"/>, read by
        /// <see cref="WritesProtected"/>); none for every other refusal. What an operator is told to mark or force.</summary>
        public IReadOnlyList<Vector2s> Zones = Array.Empty<Vector2s>();
        /// <summary>A way onto a location arriving as another way into it does (<see cref="BesideItsApproachRefusal"/>): the
        /// location, and where that way's road is: a duplicate, which generation drops whole or searches again from that road (<see cref="GenerateRoad"/>, <see cref="DuplicateWhole"/>).</summary>
        public (Vector2 location, Vector2 onItsRoad)? ReEnd;
        /// <summary>A road kept at a Location's ring meeting its serving road farther than straight away (<see cref="KeptAtItsRingBesideItsRoad"/>):
        /// searched again from that road (<see cref="ReEnd"/>), never dropped whole, keeping its own way in if refused so.</summary>
        public bool Farther;
        public Refusal(string reason, string said, Vector2 at, params Vector2[] marks)
        {
            (Reason, Said, At) = (reason, said, at);
            Marks = marks.Length > 0 ? marks : new[] { at };
        }
        public Refusal(string reason, Vector2 at) : this(reason, reason, at) { }
    }

    /// <summary>Why a road with shallow water no ford style may cross is refused (<see cref="InvalidCrossings"/>).</summary>
    internal const string ShallowWaterRefusal = "shallow water too long or deep to cross";
    /// <summary>Why a road with a bridge deck through the ground between its banks is refused (<see cref="InvalidCrossings"/>).</summary>
    internal const string DeckThroughGroundRefusal = "a bridge deck through the ground between its banks";
    /// <summary>Why a road held to a road already laid on more than <see cref="JunctionFillLimit"/> of fill is refused (<see cref="HeldRidges"/>).</summary>
    internal static string JunctionRidgeRefusal => $"a junction ridge: held to a road on more than {JunctionFillLimit:F0} m of fill";
    /// <summary>Why a road along a ridge is refused (<see cref="AlongARidge"/>).</summary>
    internal const string RidgeRoadRefusal = "along a ridge";
    /// <summary>Why a road in a trench is refused (<see cref="AlongARidge"/>).</summary>
    internal const string TrenchRoadRefusal = "in a trench";

    /// <summary>
    /// A road along a ridge or in a trench (<see cref="Ridges"/>, read on the ground as the Locations placed before roads leave
    /// it, as generation's ridge re-route reads it, <see cref="GroundBeforeRoads(WorldGenerator)"/>): the ground lower (a ridge) or higher (a trench) on both sides by more than
    /// RoadRidges.Depth over RoadRidges.MinLength or more of it (in a biome with its own values, RoadRules.For(...).Ridge, a
    /// stretch not long by more than its override's depth). Said with how deep and how long, and where it starts, its
    /// reason (<see cref="RidgeRoadRefusal"/> or <see cref="TrenchRoadRefusal"/>) in <paramref name="reason"/>; null where
    /// none. A shorter stretch is a blip RoadRidges does not find, and is built. Judged on every road, with an earthwork cap
    /// or without: the re-route round it (<see cref="OffRidges"/>) runs only with one, the verdict always.
    /// </summary>
    internal static string? AlongARidge(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings, out Vector2 at, out string reason, RoadRules rules) =>
        AlongARidge(plans, crossings, LinesAtEnds(plans, crossings, Array.Empty<RoadStairSpan>(), rules), out at, out reason, rules);

    /// <summary><see cref="AlongARidge(List{RoadSpatialGrid.PlannedPath}, IReadOnlyList{RoadCrossing}, out Vector2, out string)"/>, with what the road lays at
    /// its ends read along its line (<paramref name="atEnds"/>, LaidAtEnds.Lines: its junctions' fill, its staircases' start pads).</summary>
    internal static string? AlongARidge(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings, IReadOnlyList<RoadRidges.AtEnd> atEnds,
        out Vector2 at, out string reason, RoadRules rules)
    {
        at = default;
        reason = RidgeRoadRefusal;
        foreach (RoadRidges.Stretch stretch in Ridges(plans, crossings, atEnds, rules))
        {
            at = stretch.Points[0];
            bool ridge = stretch.Kind == RoadRidges.Kind.Ridge;
            reason = ridge ? RidgeRoadRefusal : TrenchRoadRefusal;
            return FormattableString.Invariant($"{reason}: {stretch.Worst:F1} m {(ridge ? "over" : "under")} the ground on both sides for {stretch.Length:F0} m");
        }
        return null;
    }

    /// <summary>Why a road with a step no one walks up between two of its stretches is refused (<see cref="WalkStep"/>).</summary>
    internal const string WalkStepRefusal = "a step between two of its stretches no one walks up";
    /// <summary>How far apart two points of a road's stretches are read for a step between them (<see cref="WalkStep"/>), metres:
    /// a planned point's spacing and a half (planned points stand about a metre apart), so only points side by side are
    /// compared, never two a stretch of road apart. Two points of one piece no further apart than this along it are a step
    /// of that piece, not two stretches side by side.</summary>
    internal const float WalkStepReach = 1.5f;

    /// <summary>
    /// A step a player cannot walk up between two points of the road's stretches (its pieces, its ends carried into their
    /// locations and its ways onto their landings; a ford painted on its bed is ground, not judged) standing within
    /// <see cref="WalkStepReach"/> of each other: two pieces of road that do not meet (<see cref="PiecesMeet"/>, the one
    /// verdict: within the grade cap over the distance between them, or within a step, never the two summed). Two stretches
    /// side by side (a sharp corner where the road's end meets its way onto a landing, climbing out of it on one and down on
    /// the other, two legs at a fold) can stand a step apart. Two points of one piece are two stretches only where the piece
    /// does not join them within <see cref="WalkStepReach"/> along it (a fold); nearer along it they are steps of that piece,
    /// whose grade has one judge on the schedule it was limited on (RoadGrade.Limit, RoadSpatialGrid.WorstOverLimit: each
    /// edge at RoadGrade.EdgeLimit of <see cref="RoadSpatialGrid.PlannedPath.Grades"/>, a last-resort pitch's edges at their
    /// own grade), never judged here again. Its staircases' start pads (<paramref name="pads"/>, RoadStairRuns.StartPads, as its
    /// commit stores them) are stretches of it too, each its own piece: a pad that reaches a step below another of its stretches
    /// (a turned staircase's foot pad beside its own top) is a step no one walks up, as the walk gate reads every stored point.
    /// Said with the step and where; null where none.
    /// </summary>
    internal static string? WalkStep(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at, IReadOnlyList<RoadSpatialGrid.PlannedPath>? pads = null)
    {
        at = default;
        var points = new List<(Vector2 p, float h, int piece, float along)>();
        // A piece that starts on the very point the one before it ends on (a road and its way in planned as one, split at their
        // joint: RoadNetworkGenerator.PlanWayIn) goes on as that piece: its steps there are the one piece's, not two stretches.
        int line = -1;
        float along = 0f;
        Vector2? lastEnd = null;
        for (int k = 0; k < plans.Count; k++)
        {
            RoadSpatialGrid.PlannedPath plan = plans[k];
            if (plan.FollowTerrain) { lastEnd = null; continue; }
            int n = Mathf.Min(plan.Points.Count, plan.Heights.Count);
            if (n == 0) continue;
            bool goesOn = lastEnd is Vector2 e && e == plan.Points[0];
            // Its joint, the one point both pieces stand on: each piece's grade judge read only its own heights there, so the two
            // heights are judged here as two pieces meeting (PiecesMeet over no gap: within a step).
            if (goesOn && points.Count > 0 && !PiecesMeet(FloatBits.Abs(points[points.Count - 1].h - plan.Heights[0]), 0f))
            {
                at = plan.Points[0];
                return FormattableString.Invariant($"{WalkStepRefusal}: {FloatBits.Abs(points[points.Count - 1].h - plan.Heights[0]):F2} m over 0.0 m");
            }
            if (!goesOn) { line++; along = 0f; }
            for (int i = 0; i < n; i++)
            {
                if (i > 0) along += Vector2.Distance(plan.Points[i - 1], plan.Points[i]);
                if (goesOn && i == 0) continue;
                points.Add((plan.Points[i], plan.Heights[i], line, along));
            }
            lastEnd = plan.Points[n - 1];
        }
        // Each start pad its own piece: level, its points never steps of one another.
        if (pads != null)
            foreach (RoadSpatialGrid.PlannedPath pad in pads)
            {
                line++;
                for (int i = 0; i < Mathf.Min(pad.Points.Count, pad.Heights.Count); i++) points.Add((pad.Points[i], pad.Heights[i], line, 0f));
            }
        var bins = new Dictionary<(int, int), List<int>>();
        (int, int) Bin(Vector2 p) => (Mathf.FloorToInt(p.x / WalkStepReach), Mathf.FloorToInt(p.y / WalkStepReach));
        for (int i = 0; i < points.Count; i++)
        {
            var (bx, bz) = Bin(points[i].p);
            for (int x = -1; x <= 1; x++) for (int z = -1; z <= 1; z++)
            {
                if (!bins.TryGetValue((bx + x, bz + z), out var list)) continue;
                foreach (int j in list)
                {
                    float d = Vector2.Distance(points[i].p, points[j].p);
                    if (d > WalkStepReach) continue;
                    // Steps of one piece: its grade judge's.
                    if (points[i].piece == points[j].piece && points[i].along - points[j].along <= WalkStepReach) continue;
                    float rise = FloatBits.Abs(points[i].h - points[j].h);
                    if (PiecesMeet(rise, d)) continue;
                    at = points[i].p;
                    return FormattableString.Invariant($"{WalkStepRefusal}: {rise:F2} m over {d:F1} m");
                }
            }
            if (!bins.TryGetValue(Bin(points[i].p), out var own)) bins[Bin(points[i].p)] = own = new List<int>();
            own.Add(i);
        }
        return null;
    }

    /// <summary>Why a road with a crossing the built road does not allow is refused (<see cref="BuiltRefusal"/>), of every kind.</summary>
    internal const string BuiltRoadRefusalReason = "a crossing the built road does not allow";

    /// <summary>Why a road with a bridge with no road beyond one of its banks is refused (<see cref="DanglingBridge"/>).</summary>
    internal const string DanglingRefusal = "a bridge with no road at one end";

    /// <summary>
    /// Why a planned road may not be built as it stands, and where; null when it may. The one list of the refusals of a road
    /// as planned (one hard acceptance), for every path that judges one before anything of it is stored:
    /// generation's final check (GenerateRoadCore, a road_connect's plan with it), an approach trial (<see cref="PlanFromPath"/>),
    /// a marked manual road (ManualRoads.PrepareCore) and a staircase's end floor (RoadStairRuns.EndFloors). Each is asked of
    /// its own owner, in this order: earthwork past the terrain limit, over the road and its ends carried on into their
    /// locations (<see cref="PastTerrainLimit(List{RoadSpatialGrid.PlannedPath}, float, List{Vector2})"/>); a crossing no style
    /// may take or a deck through the ground (<see cref="InvalidCrossings"/>); a junction ridge (<see cref="HeldRidges"/>);
    /// a road along a ridge or in a trench (<see cref="AlongARidge"/>, over the road, its ends carried on into their locations and its ways onto their landings); a step no one walks up between two of its stretches (<see cref="WalkStep"/>, over the same); running under the deck of a viaduct in the network (<see cref="UnderALaidDeck"/>); crossing or running beside another
    /// road or on a staircase's flight (<see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2, out RoadStairRuns.FlightLanding?, bool, RoadStairRuns.FlightLanding?)"/>);
    /// the ground under a structure another road planned changed by what it writes (<see cref="UnderAPlannedStructure"/>, over
    /// <see cref="Written"/>); a staircase its road does not meet where it ends (RoadStairRuns.ConnectionRefusal); a crossing
    /// of any kind with road under its deck, or a valley viaduct's pier under the floor (<see cref="BuiltRefusal"/>); a crossing's structure in
    /// another location (<see cref="InAnotherLocation"/>) or built in no kit (<see cref="WithNoKit"/>); a bridge with no road beyond
    /// it (<see cref="DanglingBridge"/>); a staircase its kit would refuse (<see cref="StairsRefusal"/>); and, where the
    /// network goes round any zone, a footprint that writes into one (<see cref="WritesProtected"/>).
    /// What a path knows of the road beyond its plans, crossings and staircases is in <paramref name="road"/> and is only ever
    /// more context, never a check left out: its search path's ends (<see cref="PlannedRoad.Path"/>, where a bank may be the
    /// location itself), its ways onto placed locations' landings, its ends carried into their locations and its approach staircases
    /// (generation's location ends), and the landing it was laid onto a flight with (<see cref="PlannedRoad.Landing"/>: that
    /// flight is met by it, and its staircase is not another road's to keep clear of). <paramref name="written"/>: what the
    /// road writes, as the checks read it (null where refused before it is read), the one footprint its commit stores.
    /// Generation searches again round most of these before it asks; a manual road, which has no other route, is refused
    /// with the reason.
    /// </summary>
    internal static Refusal? RoadRefusal(PlannedRoad road, out WrittenRoad? written, RoadRules rules)
    {
        Refusal? refused = RoadRefusalOnce(road, out written, rules);
        // Refused at a foot whose sunk step stands unburied on the finished ground: laid once more with that
        // step dropped and asked again, by every caller of the one list alike.
        if (refused != null && WithSunkFeetDropped(road, refused, out WrittenRoad? again, rules) is var dropped && dropped.asked)
        {
            if (dropped.refusal == null) { written = again; return null; }
            return dropped.refusal;
        }
        return refused;
    }

    // Match the save reader's strict radius on what will actually be stored, including
    // earthwork and laid end lines that can extend beyond the search path.
    internal static Refusal? WorldEdgeRefusal(ManualAppend footprint, IReadOnlyList<(StairRun run, StairPlan Plan)> deckFlights)
    {
        static Refusal? CheckPath(RoadSpatialGrid.PlannedPath path)
        {
            foreach (Vector2 point in path.Points)
                if (!RoadConstants.InWorld(point)) return new Refusal("road point outside the world", point);
            return null;
        }

        static Refusal? CheckCuts(List<Vector3> cuts)
        {
            foreach (Vector3 cut in cuts)
            {
                var point = new Vector2(cut.x, cut.z);
                if (!RoadConstants.InWorld(point)) return new Refusal("road cut outside the world", point);
            }
            return null;
        }

        foreach (var path in footprint.WithFills)
            if (CheckPath(path) is Refusal road) return road;
        foreach (var path in footprint.IntoLocation)
            if (CheckPath(path) is Refusal entry) return entry;
        foreach (var end in footprint.AtEnds)
            if (CheckPath(end.Line) is Refusal line) return line;
        foreach (var flight in deckFlights)
            if (CheckCuts(flight.Plan.Cuts) is Refusal deck) return deck;
        // The mounds under its structures' piers and footings are stored as road points too (CrossingGround.CommitGround).
        foreach (var mound in footprint.Ground.MoundPlans())
            foreach (Vector2 point in mound.Points)
                if (!RoadConstants.InWorld(point)) return new Refusal("road mound outside the world", point);
        return CheckCuts(footprint.StairCuts) ?? CheckCuts(footprint.Ground.Cuts);
    }

    /// <summary><see cref="RoadRefusal"/> asked once, of the road as it is laid.</summary>
    private static Refusal? RoadRefusalOnce(PlannedRoad road, out WrittenRoad? written, RoadRules rules)
    {
#if ROADS_TESTS
        written = null;
        if (RefusedFirst?.Invoke(road) is Refusal first) return first;
#endif
        written = null;
        List<RoadSpatialGrid.PlannedPath> plans = road.Plans;
        List<RoadCrossing> crossings = road.Crossings;
        List<RoadStairSpan> stairs = road.Stairs;
        Vector2 at;
        // Its ends at its locations first, in the order generation plans them, the meeting with the network among them.
        if (LocationEndRefusal(road, rules) is Refusal locationEnd) return locationEnd;
        // What it lays at its ends besides its pieces (its junctions' fill, its staircases' start pads), read once: its ridge judge
        // reads their stretches along its line and its commit stores them (Written).
        LaidAtEnds atEnds = AtEnds(plans, crossings, OwnStairs(stairs, road.Entries), road.Landing, whole: true, rules);
        // A staircase of its own whose start pad its own cuts dig away (RoadEndRing.DugAway): its lay is rejected, never stored
        // over the hole (the writer takes a lower cut over the pad's fill).
        if (atEnds.Dug.Count > 0)
        {
            System.Threading.Interlocked.Increment(ref PadsDugAwayRefused);
            if (RoadsLog) Log.LogInfo("[STAIRS] refused: " + atEnds.Dug[0].why);
            return new Refusal(RoadStairRuns.PadDugAway, atEnds.Dug[0].at) { Tag = "[STAIRS]" };
        }
        IReadOnlyList<RoadRidges.AtEnd> ridgeEnds = road.AtEnds is { Count: > 0 } known ? atEnds.Lines.Concat(known).ToList() : atEnds.Lines;
        // Its own shape (ShapeRefusal, the one assembly a way in asks too), the pitch budget among them: a last-resort pitch
        // (RoadPitches.AsLastResort) within its island's share of the world's pitch budget (off an island worker, the world's)
        // and spaced from every other, over everything it stores, as the ridge is read; its pitches kept for its commit to record
        // as judged (ManualAppend.Pitches).
        var extras = new List<RoadSpatialGrid.PlannedPath>(road.Carried);
        foreach (var entry in road.Entries) if (entry.road != null) extras.Add(entry.road);
        List<RoadPitches.Pitch> pitches = new();
        if (ShapeRefusal(plans, extras, crossings, road.RidgeCrossings, ridgeEnds, rules, walked =>
                RoadPitches.PitchRefusal(rules, walked, RoadGrade.Configured, out Vector2 pitchAt, out pitches) is string pitch ? new Refusal(pitch, pitchAt) : null, atEnds.Pads,
                walk: false)
            is Refusal shaped)
            return shaped;
        if (UnderALaidDeck(plans, out at) is string underDeck) return new Refusal(underDeck, at);
        // Met again as finished, but where its location ends' meeting was asked of these very plans (no landing nor approach
        // changed them since): the same verdict.
        if ((!road.Ends.MeetingAsked || road.Ends.ChangedSinceMeeting)
            && MeetingRefusal(plans, out at, out _, landOnFlight: false, rules, laidWith: road.Landing) is string meeting) return new Refusal(meeting, at);
        foreach (RoadSpatialGrid.PlannedPath edge in road.Carried)
            if (MeetingRefusal(new List<RoadSpatialGrid.PlannedPath> { edge }, out at, rules) is string carriedMeeting)
                return new Refusal(carriedMeeting, at);
        // Nothing it writes changes the ground under a structure another road planned (the one keep-clear), of the road as it
        // would be stored, the staircase it lands on its own.
        written = Written(plans, crossings, stairs, road.Entries, road.Carried, rules, road.Path.Count > 1 ? road.Path : null, road.Landing, atEnds);
        written.Footprint.Pitches = pitches;
        List<Vector2> roadEnds = road.Path.Count > 1 ? road.Path : plans.SelectMany(p => p.Points).ToList();
        string? named = roadEnds.Count > 1 ? FormattableString.Invariant(
            $"({roadEnds[0].x:F1}, {roadEnds[0].y:F1}) -> ({roadEnds[roadEnds.Count - 1].x:F1}, {roadEnds[roadEnds.Count - 1].y:F1})") : null;
        if (UnderAPlannedStructure(written.Footprint, crossings, stairs, out at, out string keptClear, road.Landing?.Run, named, rules) is string underStructure)
            return new Refusal(keptClear, underStructure, at) { Tag = "[KEEPCLEAR]" };
        // The staircases it lays (its own, its approaches, its ways onto its locations' landings).
        var laid = stairs.FindAll(st => !st.Existing);
        var laying = new List<RoadStairSpan>(laid);
        foreach (var entry in road.Entries) if (entry.stairs != null) laying.Add(entry.stairs);
        // No staircase of its own ends at the Location it ends at, where that Location's rule says none serves it (LocationRules, the one
        // owner; a through road to another destination may climb past it). Only Locations placed first are known here.
        var endLocations = new List<PlacedLocation>();
        if (road.Ends.Any)
        {
            if (road.Ends.StartAtLocation && road.Ends.StartLocation != null) endLocations.Add(road.Ends.StartLocation);
            if (road.Ends.EndAtLocation && road.Ends.EndLocation != null) endLocations.Add(road.Ends.EndLocation);
        }
        if (LocationRules.NoStaircaseEndingAt(laid, endLocations, out Vector2 atRule) is string ruled) return new Refusal(ruled, atRule) { Tag = "[STAIRS]" };
        // Its staircases met by their road where they end, by the ring (read on no ground); every end of them on the finished ground is
        // read with the structure ends it meets, in the one finished-ground judge (FinishedRefusal).
        string? unconnected = RoadStairRuns.ConnectionRefusal(laying, plans, out at, rules);
        if (unconnected != null) return new Refusal(unconnected, at) { Tag = "[STAIRS]" };
        // A crossing the built road does not allow refuses it, of every kind alike (a viaduct, a river bridge, a span): none
        // is built with road under its deck. Of the crossings it stores of its own (WrittenRoad.Stored: none a road laid before
        // it carries, which it never builds), each structure read on the ground as the road would be stored (its Written): the
        // crossing bans' ground.
        if (BuiltRefusal(plans, written.Stored, out at, out string built, rules, written.Footprint) is RoadCrossing unmet)
            return new Refusal(BuiltRoadRefusalReason + " (" + built + ")", built, at, unmet.FromBank, unmet.ToBank);
        // One keep-out for every staircase's walk, whichever is laid first (StairKeepOut, its one owner): each
        // staircase it lays out of every structure body and every staircase laid before it, its own structures but their joints
        // with it among them; and each structure it stores out of every staircase's walk laid before it. Off: nothing asked.
        if (StairKeepOut.WalkRefusal(laying, crossings, GenerationWorld, out at, rules) is string inABody)
            return new Refusal(StairKeepOut.WalkInABody, inABody, at) { Tag = "[STAIRS]" };
        if (StairKeepOut.StructureRefusal(written.Stored, GenerationWorld, out at, rules) is string throughAWalk)
            return new Refusal(StairKeepOut.ThroughAWalk, throughAWalk, at) { Tag = "[STAIRS]" };
        if (InAnotherLocation(plans, crossings, out at, out string inLocation, rules, written.Footprint) != null) return new Refusal(StructureInAnotherLocation, inLocation, at);
        if (WithNoKit(crossings, out at, out string noKit, rules, written.Footprint) != null) return new Refusal(DeckWithNoKit, noKit, at);
        // A bank at the road's own start or end is the location itself: its search path's ends where known, else its plans'.
        List<Vector2> ends = road.Path.Count > 1 ? road.Path : plans.SelectMany(p => p.Points).ToList();
        if (ends.Count > 1 && DanglingBridge(plans, crossings, ends[0], ends[ends.Count - 1], out RoadCrossing dangling, rules, stairs))
            return new Refusal(DanglingRefusal, DanglingRefusal, dangling.Center, dangling.FromBank, dangling.ToBank);
        // Each staircase it lays (its own, location staircases, and deck flights), as what it writes lays them, read by its kit's
        // support response, unknown-ground check, and support-in-walkway checks on the ground as the road would be stored.
        var deckFlights = DeckFlightRuns(written.Stored, written.Own).ConvertAll(f => (f.run, f.flight.Plan));
        if (WorldEdgeRefusal(written.Footprint, deckFlights) is Refusal outside) return outside;
        if (StairsRefusal(written.Footprint, out at, rules, deckFlights, plans) is string unheld) return new Refusal(unheld, at) { Tag = "[STAIRS]" };
        // The one finished-ground judge (FinishedRefusal): every place it meets steps (its staircases' ends, the structure ends it meets),
        // and its grade and walk, with every cut and fill of the network so far and its own, and the laid roads its
        // earthwork moves judged again with it. Last: the costliest read, asked only of a road every other judge passes.
        if (FinishedRefusal(road, written, rules) is Refusal finished) return finished;
        // The one final check of its whole footprint against the zones the network goes round, where it goes round any.
        if (NetworkCutoff.AvoidsAny && WritesProtected(plans, written, out List<Vector2s> into, rules) is Vector2 protectedAt)
            return new Refusal(ProtectedZoneRefusal, protectedAt) { Zones = into };
        return null;
    }

    /// <summary>
    /// The one list's judges of a road's own shape, in its order, over everything it stores: its <paramref name="plans"/> and
    /// <paramref name="extras"/> (its ends carried into their locations, its ways onto landings). Earthwork past the terrain limit
    /// (<see cref="PastTerrainLimit(List{RoadSpatialGrid.PlannedPath}, float, List{Vector2})"/>); a crossing no style may take or a
    /// deck through the ground (<see cref="InvalidCrossings"/>); a junction ridge (<see cref="HeldRidges"/>); a ridge or trench along
    /// it, read in travel order (<see cref="AlongARidge"/> over <see cref="InTravelOrder"/>, its ridges judged from
    /// <paramref name="ridgeCrossings"/> where given, else its <paramref name="crossings"/>, with what it lays at its ends along its line,
    /// <paramref name="atEnds"/>: LaidAtEnds.Lines, its junctions' fill and its staircases' start pads); <paramref name="between"/> over
    /// everything it stores (the final check's pitch budget); and a step no one walks up between two of its stretches, in travel
    /// order as the ridge is read, its staircases' start pads <paramref name="pads"/> among them (<see cref="WalkStep"/>), unless
    /// <paramref name="walk"/> is false: the final check judges the walk on the finished ground instead (<see cref="FinishedRefusal"/>,
    /// one walk surface), where that judge is on. Asked by the final check (<see cref="RoadRefusal"/>) and by a way onto a
    /// landing as it is planned (<see cref="PlanWayIn"/>, so a start that fails moves on to the next): one assembly, the same
    /// inputs. Null where none refuses.
    /// </summary>
    internal static Refusal? ShapeRefusal(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadSpatialGrid.PlannedPath> extras,
        List<RoadCrossing> crossings, IReadOnlyList<RoadCrossing>? ridgeCrossings, IReadOnlyList<RoadRidges.AtEnd> atEnds,
        RoadRules rules, Func<List<RoadSpatialGrid.PlannedPath>, Refusal?>? between = null, IReadOnlyList<RoadSpatialGrid.PlannedPath>? pads = null, bool walk = true)
    {
        var where = new List<Vector2>();
        List<RoadSpatialGrid.PlannedPath> stored = extras.Count == 0 ? plans : plans.Concat(extras).ToList();
        if (PastTerrainLimit(stored, rules.EarthworkLimit, where) > 0) return new Refusal(EarthworkRefusal(rules), where[0]);
        if (InvalidCrossings(crossings, where) > 0)
            return new Refusal(crossings.Exists(c => c.Invalid && c.Shallow) ? ShallowWaterRefusal : DeckThroughGroundRefusal,
                where.Count > 0 ? where[where.Count - 1] : default);
        if (HeldRidges(stored, where) > 0) return new Refusal(JunctionRidgeRefusal, where[where.Count - 1]);
        List<RoadSpatialGrid.PlannedPath> walked = InTravelOrder(plans, extras);
        if (AlongARidge(walked, ridgeCrossings ?? crossings, atEnds, out Vector2 at, out string alongWhy, rules) is string ridge) return new Refusal(alongWhy, ridge, at);
        if (between?.Invoke(stored) is Refusal refused) return refused;
        if (walk && WalkStep(walked, out at, pads) is string step) return new Refusal(WalkStepRefusal, step, at);
        return null;
    }

    /// <summary>
    /// <see cref="RoadRefusal"/>'s reason, said with what it is refused for, of a road known only by its plans, crossings and
    /// <paramref name="stairs"/> (a test's, a staircase's end floor): the one list with no more context; its ridges judged from
    /// <paramref name="ridgeCrossings"/> where given (the road's own crossings, a piece judged apart from them: PlannedRoad.RidgeCrossings), with
    /// <paramref name="atEnds"/> what it lays at its ends that its staircases do not tell (PlannedRoad.AtEnds).
    /// </summary>
    internal static string? BuiltRoadRefusal(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, out Vector2 at,
        RoadRules rules, IReadOnlyList<RoadStairSpan>? stairs = null, IReadOnlyList<RoadCrossing>? ridgeCrossings = null, IReadOnlyList<RoadRidges.AtEnd>? atEnds = null)
    {
        Refusal? refused = RoadRefusal(new PlannedRoad { Plans = plans, Crossings = crossings, Stairs = stairs?.ToList() ?? new(), RidgeCrossings = ridgeCrossings, AtEnds = atEnds }, out _, rules);
        at = refused?.At ?? default;
        return refused?.Said;
    }

    /// <summary>
    /// What generation searches a road again round, where it can, and where: a stretch held to a road already laid more than
    /// <see cref="HoldPullLimit"/> off its own profile (HeldOffProfile, the earthwork re-route), then a trench or ridge
    /// (RoadRidges, read on the ground as <see cref="OffRidges"/> reads it); asked only as GenerateRoadCore asks them, with an
    /// earthwork cap and its retries. Null where none. Generation builds a road anyway where no way round clears these, but for
    /// a trench or ridge, which the one list refuses (<see cref="AlongARidge"/>); a road
    /// with no other way to search (a staircase's end carried on to its first stair, tried once) is refused for them instead:
    /// the consequence of its one try, not another rule. Its ridges judged from <paramref name="crossings"/> (the road's own
    /// viaducts among them, <see cref="Ridges(List{RoadSpatialGrid.PlannedPath}, IReadOnlyList{RoadCrossing}, IReadOnlyList{RoadRidges.AtEnd})"/>), none where not given, with what it lays at
    /// its ends along its line (<paramref name="atEnds"/>, as the one list reads them; where not given, its junctions' fill on its own pieces).
    /// </summary>
    internal static string? SearchedRound(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at, RoadRules rules, IReadOnlyList<RoadCrossing>? crossings = null,
        IReadOnlyList<RoadRidges.AtEnd>? atEnds = null)
    {
        at = default;
        if (!rules.EarthworkCapped) return null;
        var where = new List<Vector2>();
        if (rules.EarthworkRetries > 0 && HeldOffProfile(plans, where) > 0)
        { at = where[0]; return $"held to a road more than {HoldPullLimit:F0} m off its profile"; }
        if (rules.RidgeRetries > 0 && Ridges(plans, crossings ?? Array.Empty<RoadCrossing>(), atEnds ?? LinesAtEnds(plans, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), rules), rules) is { Count: > 0 } ridges)
        {
            at = ridges[0].Points[0];
            return FormattableString.Invariant($"a {(ridges[0].Kind == RoadRidges.Kind.Ridge ? "ridge" : "trench")}: {ridges[0].Worst:F1} m for {ridges[0].Length:F0} m");
        }
        return null;
    }

    /// <summary>What a road stores of its planned pieces: none of what rides the network (RoadRide.Own), with its own decks
    /// (a spanned ford's, a bridge's whose ends are not met) kept clear.</summary>
    internal static List<RoadSpatialGrid.PlannedPath> OwnPieces(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings,
        out float ridden, out List<RoadRide.Segment> decks, RoadRules rules)
    {
        decks = RoadRide.DeckLines(plans, crossings.FindAll(c => (c.Kind == CrossingKind.Ford && c.Style == FordStyle.Span) || (c.Kind == CrossingKind.Bridge && !MeetsTheRoad(c, rules))));
        return RoadRide.Own(plans, out ridden, decks);
    }

    /// <summary>The search a road is planned with: generation's finders and a manual road's alike.</summary>
    internal static RoadPathfinder NewFinder(WorldGenerator world, float locationClearance, RoadRules rules)
    {
        var finder = new RoadPathfinder(world, rules) { LocationClearance = locationClearance };
        ConfigureFinder?.Invoke(finder);
        return finder;
    }

    /// <summary>Tests' settings for every search this thread makes (NewFinder), generated and manual alike.</summary>
    [ThreadStatic] private static Action<RoadPathfinder>? ConfigureFinder;
    internal static void ConfigureFinders(Action<RoadPathfinder>? configure) => ConfigureFinder = configure;


    /// <summary>The cap a game runs with: the level-delta clamp the game itself applies (<see cref="RoadConstants.TerrainDeltaMax"/>).</summary>
    internal const float DefaultEarthworkCap = RoadConstants.TerrainDeltaMax;

    // ---- The earthwork cap as each kind of rule reads it: the one place its unset case (EarthworkCap 0) is decided ----
    // Three readings, each meant, none a copy of another:
    //  - EarthworkCapped: the searches that exist only to keep a road within the cap (the re-routes round deep earthwork,
    //    held stretches and ridges; the humps laid as road) run only with one.
    //  - EarthworkLimit: what a road, a landing or a structure's end is judged by; without a cap there is no limit. A test
    //    skipped and a limit no height passes are the same reading.
    //  - Shaped: how far ground is cut or filled to a height (a start pad, an ease's reach, ground no road is cut through):
    //    within the limit, and never past what the terrain itself moves (RoadConstants.TerrainDeltaMax, where the game
    //    clamps a level delta). Without a cap, the terrain's own.



    /// <summary>How far ground is shaped within <paramref name="limit"/>: never past what the terrain moves
    /// (<see cref="RoadConstants.TerrainDeltaMax"/>).</summary>
    internal static float Shaped(float limit) => Mathf.Min(limit, RoadConstants.TerrainDeltaMax);


    /// <summary>Crossings that may not be built, counted into the earthwork re-route so the search goes round them:
    /// shallow water no ford style may cross (too long or deep), and a bridge whose deck would meet ground between its
    /// banks (RoadCrossingDetector.ClearOfGround). Each adds its banks and the line between to
    /// <paramref name="where"/> (the cells priced up).</summary>
    internal static int InvalidCrossings(List<RoadCrossing> crossings, List<Vector2>? where)
    {
        int n = 0;
        foreach (var c in crossings)
        {
            if (!c.Invalid) continue;
            n++;
            if (where == null) continue;
            float len = Vector2.Distance(c.FromBank, c.ToBank);
            int k = Mathf.Max(1, Mathf.CeilToInt(len / 16f));
            for (int i = 0; i <= k; i++) where.Add(Vector2.Lerp(c.FromBank, c.ToBank, (float)i / k));
        }
        return n;
    }
    internal static int EarthworkRetries => RoadRules.Ambient.EarthworkRetries;
    /// <summary>Searches round a road's trenches and ridges (<see cref="RoadRidges"/>) per road; 0 is none. As set (RoadRules, the config's; tests vary it).</summary>
    internal static int RidgeRetries => RoadRules.Ambient.RidgeRetries;
    private static int m_ridgeReroutes;
    /// <summary>Roads re-routed off a trench or ridge this generation.</summary>
    internal static int RidgeReroutes => m_ridgeReroutes;


    /// <summary>A road's trenches and ridges as generation judges them, on every path that asks (the one list's
    /// <see cref="AlongARidge"/>, the re-route round them, the searched-round verdict, the hump check): RoadRidges.Find of its
    /// planned pieces on the ground as the Locations placed before roads leave it (<see cref="GroundBeforeRoads(WorldGenerator)"/>: the ground the
    /// earthwork cap reads, so a way in over a Location's levelled pad is
    /// judged on that pad, not on the slope its levelling buried; the natural ground elsewhere), a stretch in a biome with its own
    /// ridge values judged by them
    /// (RoadRules.For(...).Ridge: the Mistlands'), where its viaduct reach lets it
    /// (RoadRidges.Judged): from the bank ends of the road's own viaducts among <paramref name="crossings"/> (one it rides
    /// included) and of the viaducts laid in the network this island sees (<see cref="KeepClearOfViaducts"/>). A viaduct
    /// another road lays later is not known yet. A trench or ridge through a junction at an end of one of its runs counts as one:
    /// the road as it will be stored (<see cref="OwnPieces"/>: what rides the laid road it comes onto left out, so the junction is
    /// where it meets that road, as the network holds it) read with the stored stretch of each laid road it meets there, in travel
    /// order (RoadSpatialGrid.JoinedAt, RoadRidges.Joined), so every path that asks reads the
    /// same assembly. A road with no run's end within RoadRide.Reach and RoadRidges.Link of a laid road meets none. Read with
    /// what the road lays at its ends besides its pieces, along its line (<paramref name="atEnds"/>, LaidAtEnds.Lines through
    /// RoadRidges.WithEnds: its junctions' fill carried onto the met road's centreline, RoadJunctionFillet.For, and its
    /// staircases' start pads, RoadStairRuns.StartPads: the player sees one embankment), each
    /// as its owner lays it, at the end of the run it goes on from, on the road and on the road as stored alike.</summary>
    internal static List<RoadRidges.Stretch> Ridges(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadRidges.AtEnd> atEnds, RoadRules rules)
    {
        List<RoadSpatialGrid.PlannedPath> line = RoadRidges.WithEnds(plans, atEnds);
        RoadRidges.Joined? joined = null;
        if (RoadSpatialGrid.NearALaidRoad(line, RoadRide.Reach + RoadRidges.Link))
            joined = RoadSpatialGrid.JoinedAt(RoadRidges.WithEnds(OwnPieces(plans, crossings as List<RoadCrossing> ?? new List<RoadCrossing>(crossings), out _, out _, rules), atEnds));
        return RoadRidges.FindLazy(line, GroundBeforeRoads(GenerationWorld), BiomeAt, () => ViaductEnds(crossings, rules), joined, rules);
    }

    /// <summary><see cref="Ridges(List{RoadSpatialGrid.PlannedPath}, IReadOnlyList{RoadCrossing}, IReadOnlyList{RoadRidges.AtEnd})"/>
    /// of a road known by its plans, crossings and staircases (<paramref name="stairs"/>; none where not given): what it lays at
    /// its ends read as its commit would lay it (<see cref="LinesAtEnds"/>).</summary>
    internal static List<RoadRidges.Stretch> Ridges(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings,
        RoadRules rules, IReadOnlyList<RoadStairSpan>? stairs = null) =>
        Ridges(plans, crossings, LinesAtEnds(plans, crossings, stairs ?? Array.Empty<RoadStairSpan>(), rules), rules);

    /// <summary>The stretches along a road's line of what it lays at its ends (<see cref="AtEnds"/>' Lines): of its
    /// <paramref name="plans"/>, <paramref name="crossings"/> and the staircases of <paramref name="stairs"/> it lays
    /// (<see cref="OwnStairs"/>), on the network as it stands with the roads its crossings raise.</summary>
    internal static List<RoadRidges.AtEnd> LinesAtEnds(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs, RoadRules rules) =>
        AtEnds(plans, crossings as List<RoadCrossing> ?? new List<RoadCrossing>(crossings), OwnStairs(stairs), null, whole: false, rules).Lines;

    /// <summary>The viaduct ends a road's stretches are measured from (<see cref="Ridges"/>): its own viaducts' and the laid ones'.</summary>
    private static RoadRidges.Viaducts ViaductEnds(IReadOnlyList<RoadCrossing> crossings, RoadRules rules)
    {
        var own = new List<Vector2>();
        foreach (RoadCrossing c in crossings)
            if (IsViaduct(c, rules)) { var (near, far) = BridgeStructures.Ends(c, GenerationWorld, rules); own.Add(near.Edge); own.Add(far.Edge); }
        var laid = new List<Vector2>();
        int me = CrossIslandReads.Me;
        lock (m_laidDecks)
            foreach (var d in m_laidDecks)
                if (d.Viaduct && CrossIslandReads.Sees(me, d.Island)) { laid.Add(d.Near.Edge); laid.Add(d.Far.Edge); }
        return new RoadRidges.Viaducts(own, laid);
    }

    /// <summary>The generation world's biome at a point of a road (None with no world).</summary>
    internal static Heightmap.Biome BiomeAt(Vector2 p) => GenerationWorld is { } world ? RoadBiome.At(world, p) : Heightmap.Biome.None;

    /// <summary>
    /// A road within the earthwork cap laid in a trench or along a ridge (<see cref="RoadRidges"/>) is searched again round
    /// it, up to <see cref="RidgeRetries"/> times, the cells round each such stretch priced up as the earthwork re-route
    /// prices them. A re-route is kept only where it lays a third fewer metres of trench and ridge, no more stretches held off
    /// its profile, and passes the safety the earthwork re-route is held to (<see cref="SafetyFaults"/>: nothing past the cap,
    /// no held ridge, no invalid crossing, no write into a zone the network goes round nor under a structure another road
    /// planned) and the network takes it as it meets it (<see cref="KeepsOffRidges"/>). Otherwise the road keeps its plan: a
    /// trench or ridge left refuses the road (<see cref="AlongARidge"/>, in the one list) and the planner tries its
    /// other candidates.
    /// </summary>
    private static (List<Vector2> path, List<RoadCrossing> crossings, List<RoadSpatialGrid.PlannedPath> plans, List<RoadStairSpan> stairs, bool startAtLocation, bool endAtLocation, RoadPlan plan) OffRidges(
        RoadPathfinder finder, (List<Vector2> path, List<RoadCrossing> crossings, List<RoadSpatialGrid.PlannedPath> plans, List<RoadStairSpan> stairs, bool startAtLocation, bool endAtLocation, RoadPlan plan) road,
        int pulled, Vector2 pathStart, Vector2 pathEnd, Vector2 startCenter, float startRadius, Vector2 endCenter, float endRadius, float width,
        Vector2? startAim, Vector2? endAim, bool startReached, bool endReached, Vector2? joinedThrough, RoadRules rules, int? iterationLimit = null)
    {
        var stretches = Ridges(road.plans, road.crossings, rules, road.stairs);
        float metres = RoadRidges.Metres(stretches);
        for (int attempt = 0; attempt < rules.RidgeRetries && stretches.Count > 0; attempt++)
        {
            int cellsBefore = finder.EarthworkPenaltyCells;
            foreach (var stretch in stretches) PenalizeStretch(finder, stretch);
            // PenalizeStretch adds to a HashSet: if no new cells were penalized on a retry, Replan would repeat the identical search.
            if (attempt > 0 && finder.EarthworkPenaltyCells == cellsBefore) break;
            var retry = Replan(finder, pathStart, pathEnd, startCenter, startRadius, endCenter, endRadius, width, startAim, endAim, startReached, endReached, rules, joinedThrough, iterationLimit);
            if (retry == null) { SayRidgeReRoute(stretches, attempt, "did not route or build (" + (RoadSpatialGrid.LastRefusal ?? "no route") + ")"); break; }
            var after = Ridges(retry.Value.plans, retry.Value.crossings, rules, retry.Value.stairs);
            if (!KeepsOffRidges(retry.Value.plans, retry.Value.crossings, retry.Value.stairs, metres, after, pulled, rules))
            {
                SayRidgeReRoute(stretches, attempt, FormattableString.Invariant($"not taken: {metres:F0} -> {RoadRidges.Metres(after):F0} m of trench and ridge{(RoadRidges.Metres(after) * 3f > metres * 2f ? "" : ", its safety or meeting refused")}"));
                stretches = after; continue;
            }
            System.Threading.Interlocked.Increment(ref m_ridgeReroutes);
            road = retry.Value;
            stretches = after;
            metres = RoadRidges.Metres(after);
        }
        // What no way round clears goes up or down on stairs: the stretches left are opened to stairs, their road priced
        // up as before and their staircases not, and searched once more.
        if (stretches.Count > 0 && finder.Stairs && rules.RidgeRetries > 0)
        {
            foreach (var stretch in stretches) PenalizeStretch(finder, stretch);
            var opened = finder.OpenToStairs(stretches.SelectMany(st => st.Points), RidgeStairReachCells);
            var retry = Replan(finder, pathStart, pathEnd, startCenter, startRadius, endCenter, endRadius, width, startAim, endAim, startReached, endReached, rules, joinedThrough, iterationLimit);
            finder.ShutToStairs(opened);
            if (retry != null && KeepsOffRidges(retry.Value.plans, retry.Value.crossings, retry.Value.stairs, metres, Ridges(retry.Value.plans, retry.Value.crossings, rules, retry.Value.stairs), pulled, rules))
            {
                System.Threading.Interlocked.Increment(ref m_ridgeStairs);
                road = retry.Value;
            }
            else SayRidgeReRoute(stretches, rules.RidgeRetries, retry == null ? "onto stairs: did not route or build" : "onto stairs: not taken");
        }
        finder.ClearEarthworkPenalty();
        return road;
    }

    /// <summary>One roads-log line for a ridge re-route attempt not taken, at the first stretch it searched round.</summary>
    private static void SayRidgeReRoute(List<RoadRidges.Stretch> stretches, int attempt, string why)
    {
        if (!RoadsLog || stretches.Count == 0) return;
        RoadRidges.Stretch first = stretches[0];
        Log.LogDebug(FormattableString.Invariant(
            $"Ridge re-route {attempt + 1} round a {(first.Kind == RoadRidges.Kind.Ridge ? "ridge" : "trench")} of {first.Length:F1} m at ({first.Points[0].x:F1}, {first.Points[0].y:F1}): {why}"));
    }

    /// <summary>Cells round a trench or ridge opened to stairs where no re-route clears it.</summary>
    internal const int RidgeStairReachCells = 1;
    private static int m_ridgeStairs;

    /// <summary>The cells round a trench or ridge priced up, a point every <see cref="EarthworkPenaltyRadius"/> along it.</summary>
    private static void PenalizeStretch(RoadPathfinder finder, RoadRidges.Stretch stretch)
    {
        Vector2? last = null;
        foreach (var p in stretch.Points)
        {
            if (last is Vector2 l && Vector2.Distance(l, p) < EarthworkPenaltyRadius * 0.5f && p != stretch.Points[stretch.Points.Count - 1]) continue;
            finder.PenalizeAround(p, EarthworkPenaltyRadius);
            last = p;
        }
    }

    /// <summary>Whether a re-planned road replaces one with <paramref name="before"/> metres of trench and ridge and
    /// <paramref name="pulled"/> stretches held off its profile: its own objective, a third fewer metres (<paramref name="after"/>)
    /// and no more held stretches, and the safety both re-route acceptances share (<see cref="SafetyFaults"/>: none, and the
    /// network takes it as it meets it, <see cref="MeetingRefusal(List{RoadSpatialGrid.PlannedPath}, out Vector2)"/>).</summary>
    private static bool KeepsOffRidges(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, List<RoadStairSpan> stairs,
        float before, List<RoadRidges.Stretch> after, int pulled, RoadRules rules)
    {
        if (RoadRidges.Metres(after) * 3f > before * 2f) return false;
        var none = new List<Vector2>();
        return SafetyFaults(plans, crossings, stairs, none, rules).Total == 0 && HeldOffProfile(plans, none) <= pulled && MeetingRefusal(plans, out _, rules) == null;
    }

    /// <summary>A planned road's faults by kind (<see cref="SafetyFaults"/>).</summary>
    internal readonly struct ReRouteFaults
    {
        /// <summary>Points past the earthwork cap, crossings that may not be built, and junction ridges (with a cap only).</summary>
        public readonly int Earthwork;
        /// <summary>Points whose writer's reach touches a zone the network goes round (<see cref="IntoProtected"/>).</summary>
        public readonly int IntoAZone;
        /// <summary>Points whose write would change the ground under a structure another road planned (<see cref="NearAPlannedStructure"/>).</summary>
        public readonly int NearAStructure;
        public int Total => Earthwork + IntoAZone + NearAStructure;
        public ReRouteFaults(int earthwork, int intoAZone, int nearAStructure) => (Earthwork, IntoAZone, NearAStructure) = (earthwork, intoAZone, nearAStructure);
    }

    /// <summary>
    /// The one safety check of a re-route (X2): what generation searches a road again round and what a re-route of it may
    /// not bring, asked by both acceptances alike, the earthwork re-route (GenerateRoadCore: fewer faults than the plan it
    /// replaces) and the ridge re-route (<see cref="KeepsOffRidges"/>: none). Earthwork past the cap, a crossing that may not
    /// be built and a junction ridge (<see cref="PastTerrainLimit(List{RoadSpatialGrid.PlannedPath}, float, List{Vector2})"/>,
    /// <see cref="InvalidCrossings"/>, <see cref="HeldRidges"/>, with a cap only), a writer's reach into a zone the network goes
    /// round (<see cref="IntoProtected"/>) and a write under a structure another road planned (<see cref="NearAPlannedStructure"/>);
    /// each offending point goes in <paramref name="where"/>, the cells priced up. Each acceptance keeps its own objective.
    /// </summary>
    private static ReRouteFaults SafetyFaults(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, List<RoadStairSpan> stairs,
        List<Vector2> where, RoadRules rules) =>
        new(rules.EarthworkCapped ? PastTerrainLimit(plans, rules.EarthworkLimit, where) + InvalidCrossings(crossings, where) + HeldRidges(plans, where) : 0,
            IntoProtected(plans, where), NearAPlannedStructure(plans, crossings, stairs, where, rules));
    /// <summary>Cells within this of an offending point are priced up.</summary>
    internal const float EarthworkPenaltyRadius = 12f;
    private static int m_earthworkReroutes, m_earthworkUnavoided;
    /// <summary>Roads refused as finished past the earthwork cap (GenerateRoadCore's last check, after its landings and
    /// carried ends), within it when first judged.</summary>
    private static int m_earthworkFinished;
    /// <summary>Where the squeeze between a location and the water refused the
    /// search: one Info line, then one Debug line per location, named from the
    /// location list, busiest first.</summary>
    private static void LogSqueeze()
    {
        var hits = RoadPathfinder.SqueezeHits.ToArray();
        int steps = 0, landings = 0;
        foreach (var kv in hits) { steps += kv.Value.steps; landings += kv.Value.landings; }
        Log.LogDebug($"  Squeeze between a location and the water: refused {steps} search step(s) and {landings} crossing landing(s) beside {hits.Length} location(s)");
        int fills = 0;
        foreach (var kv in RoadPathfinder.ShoreFillCells) fills += kv.Value;
        Log.LogDebug($"  Shallows built out beside a location: the search went through {fills} cell(s) beside {RoadPathfinder.ShoreFillCells.Count} location(s)");
        var locations = ZoneSystem.instance != null ? ZoneSystem.instance.GetLocationList() : null;
        foreach (var kv in System.Linq.Enumerable.OrderByDescending(hits, h => h.Value.steps + h.Value.landings))
        {
            var c = new Vector2(kv.Key.x, kv.Key.z);
            string? name = "?";
            if (locations != null)
                foreach (var loc in locations)
                    if (Vector2.Distance(new Vector2(loc.m_position.x, loc.m_position.z), c) < 1.5f) { name = loc.m_location.m_prefab.name ?? ""; break; }
            Log.LogDebug($"Squeeze: {name} at ({kv.Key.x},{kv.Key.z}): {kv.Value.steps} step(s), {kv.Value.landings} landing(s) refused");
        }
    }

    /// <summary>Deck ends walked in off land on built roads.</summary>
    private static int m_offLandEnds;

    /// <summary>Why a road past the earthwork cap is refused (<see cref="RoadRefusal"/>). The one owner of where a road may go (docs/OWNERS.md).</summary>
    internal static string EarthworkRefusal(RoadRules rules) => $"earthwork past the {rules.EarthworkCap:F0} m terrain limit";

    /// <summary>Whether a road point at <paramref name="p"/> stored at <paramref name="height"/> is past <paramref name="cap"/>
    /// of earthwork at its centre, over the ground before roads (<see cref="GroundBeforeRoads(WorldGenerator)"/>): a point known before its
    /// road is planned (RoadStairRuns.RoadOnto), whose width is not yet known. A planned road is measured across its width
    /// (<see cref="EarthworkAcross"/>). The one owner of the earthwork cap (docs/OWNERS.md).</summary>
    internal static bool PastTerrainLimit(Vector2 p, float height, float cap, WorldGenerator? world = null) =>
        PastTerrainLimit(height, GroundBeforeRoads(world ?? GenerationWorld)(p), cap);

    /// <summary>Whether ground cut or filled to <paramref name="height"/> from <paramref name="ground"/> is past <paramref name="cap"/>.</summary>
    internal static bool PastTerrainLimit(float height, float ground, float cap) => FloatBits.Abs(height - ground) > cap;

    /// <summary>Whether every road leaving <paramref name="bank"/> at the ground it meets there (no lower than the dry-land floor
    /// a land piece keeps) is past the earthwork cap at <paramref name="at"/>, however it is graded: the height nearest the
    /// ground there that a profile reaches at its steepest stored step (the grade cap,
    /// <see cref="RoadGrade.Configured"/>), judged by
    /// <see cref="PastTerrainLimit(float, float, float)"/> on the ground the cap is measured from (<see cref="GroundBeforeRoads(WorldGenerator)"/>)
    /// against <see cref="EarthworkLimit"/>. The planner's measure of the piece it would plan there
    /// (<see cref="PastTerrainLimit(List{RoadSpatialGrid.PlannedPath}, float, List{Vector2})"/>) then refuses it too; the search
    /// asks it of a standing-water crossing's banks (RoadPathfinder.CrossingTerrainOf). Without a cap nothing is past it.</summary>
    internal static bool PastTerrainLimitOffBank(Vector2 bank, Vector2 at, WorldGenerator world, RoadRules rules)
    {
        if (!rules.EarthworkCapped) return false;
        var ground = GroundBeforeRoads(world);
        float from = Mathf.Max(ground(bank), LandFloor), there = ground(at);
        float reach = RoadGrade.Floored * Vector2.Distance(bank, at);
        return PastTerrainLimit(Mathf.Clamp(there, from - reach, from + reach), there, rules.EarthworkLimit);
    }

    /// <summary>Whether ground cut or filled to <paramref name="height"/> from <paramref name="ground"/> stays within <paramref name="cap"/>.
    /// Not <c>!PastTerrainLimit</c>: an unknown (NaN) height or ground is neither. The one owner of the earthwork cap (docs/OWNERS.md).</summary>
    internal static bool WithinTerrainLimit(float height, float ground, float cap) => FloatBits.Abs(height - ground) <= cap;

    /// <summary>Points of the plans (not wades) cut or filled past <paramref name="cap"/> across their width
    /// (<see cref="EarthworkAcross"/>, over the ground before roads: <see cref="GroundBeforeRoads(WorldGenerator)"/>), listed in <paramref name="where"/>.</summary>
    internal static int PastTerrainLimit(List<RoadSpatialGrid.PlannedPath> plans, float cap, List<Vector2> where)
    {
        int past = 0;
        var ground = GroundBeforeRoads(GenerationWorld);
        foreach (var plan in plans)
        {
            if (plan.FollowTerrain) continue;
            past += EarthworkAcross(plan, ground, cap, p =>
            {
                if (where.Count == 0 || Vector2.Distance(where[where.Count - 1], p) > 6f) where.Add(p);
            }).Past;
        }
        return past;
    }

    /// <summary>
    /// The levelled ground before our roads, the one owner every pre-road judge reads: the ground as the Locations placed before
    /// roads leave it in their footprints, else the natural ground (<see cref="PlacedLocations.GroundAt(float, float, WorldGenerator)"/>).
    /// The earthwork cap, the ridge and trench judge (<see cref="Ridges"/>), a
    /// road's ridge to a staircase's foot (RoadStairRuns.RidgeToFoot), a ridge between an end and its Location (<see cref="BehindRidge"/>),
    /// a landing onto a standing staircase, a structure's ends and deck heights, the ground a road meets the network over, a raised
    /// ford's bank, the ground through a deck, and the crossing detector's water, banks and beds with the search's crossing step
    /// (RoadCrossingDetector.Ground: a pool, a wade's banks, a river jump's shores) read it. Never a road's own finished ground, which would hide the earthwork being measured; never for
    /// the natural-ground inputs (a Location's own levelling, island detection).
    /// </summary>
    /// <remarks>At a whole metre (a heightmap vertex, where the earthwork cap reads it: <see cref="EarthworkAcross"/>) it is
    /// read through the planning lattice (RoadStairRuns.GroundAtVertex): the same ground to the bit, read once a thread until
    /// the ground next changes.</remarks>
    private sealed class WorldGround
    {
        public readonly WorldGenerator World;
        public readonly Func<Vector2, float> Delegate;
        public WorldGround(WorldGenerator world) { World = world; Delegate = Read; }
        private float Read(Vector2 p) => GroundBeforeRoads(p.x, p.y, World);
    }

    private static WorldGround? s_worldGround;

    internal static Func<Vector2, float> GroundBeforeRoads(WorldGenerator world)
    {
        WorldGround? cached = s_worldGround;
        if (cached != null && ReferenceEquals(cached.World, world)) return cached.Delegate;
        cached = new WorldGround(world);
        s_worldGround = cached;
        return cached.Delegate;
    }

    private sealed class GroundBeforeRoadsMemo : GenerationScratch
    {
        public const int Size = 1 << 14, Mask = Size - 1;
        public WorldGenerator? World;
        public int Generation = -1;
        public ulong[]? Keys;
        public float[]? Values;
        public int[]? Stamps;
        public int Stamp = 1;
        internal override void Clear() { World = null; Generation = -1; Keys = null; Values = null; Stamps = null; Stamp = 1; }
    }

    [ThreadStatic] private static GroundBeforeRoadsMemo? t_groundBeforeRoads;

    /// <summary><see cref="GroundBeforeRoads(WorldGenerator)"/> at (<paramref name="x"/>, <paramref name="z"/>).</summary>
    internal static float GroundBeforeRoads(float x, float z, WorldGenerator world)
    {
        int ix = (int)x, iz = (int)z;
        if (ix == x && iz == z) return RoadStairRuns.GroundAtVertex(ix, iz, world);
        int gen = RoadStairRuns.GroundGeneration;
        GroundBeforeRoadsMemo memo = t_groundBeforeRoads is { Released: false } m ? m : t_groundBeforeRoads = new GroundBeforeRoadsMemo();
        if (memo.Keys == null)
        {
            memo.Keys = new ulong[GroundBeforeRoadsMemo.Size];
            memo.Values = new float[GroundBeforeRoadsMemo.Size];
            memo.Stamps = new int[GroundBeforeRoadsMemo.Size];
        }
        if (!ReferenceEquals(memo.World, world) || memo.Generation != gen)
        {
            memo.World = world;
            memo.Generation = gen;
            if (++memo.Stamp == int.MaxValue) { Array.Clear(memo.Stamps!, 0, memo.Stamps!.Length); memo.Stamp = 1; }
        }
        ulong key = ((ulong)(uint)FloatBits.ToInt(x) << 32) | (uint)FloatBits.ToInt(z);
        int slot = (int)((key * 11400714819323198485UL) >> (64 - 14)) & GroundBeforeRoadsMemo.Mask;
        if (memo.Stamps![slot] == memo.Stamp && memo.Keys[slot] == key) return memo.Values![slot];
        float h = PlacedLocations.GroundAt(x, z, world);
        memo.Keys[slot] = key;
        memo.Values![slot] = h;
        memo.Stamps[slot] = memo.Stamp;
        return h;
    }

    /// <summary>A planned piece's earthwork as <see cref="EarthworkAcross"/> measures it: its deepest cut or fill
    /// (<see cref="Worst"/>), its most fill (<see cref="Fill"/>, 0 where it fills nothing), and how many of its points have a
    /// sample past the cap they were measured against (<see cref="Past"/>).</summary>
    internal readonly struct Earthwork
    {
        public readonly float Worst, Fill;
        public readonly int Past;
        public Earthwork(float worst, float fill, int past) { Worst = worst; Fill = fill; Past = past; }
    }

    /// <summary>Points measured by <see cref="EarthworkAcross"/>, its calls, the writer's vertices it fitted and the ground
    /// reads it made, since the generation began (the summary's cost line).</summary>
    private static long s_earthworkPoints, s_earthworkReads, s_earthworkCalls, s_earthworkFits, s_earthworkKnown;
    private static int s_earthworkCounterGen;

    /// <summary>Calls of <see cref="EarthworkAcross"/>, the vertices' ground reads it asked for and those answered from the
    /// 1 m lattice (RoadStairRuns.GroundAtVertex), since the generation began.</summary>
    internal static (long calls, long reads, long known) EarthworkReads
    {
        get
        {
            t_earthwork?.FlushCounters();
            return (System.Threading.Interlocked.Read(ref s_earthworkCalls), System.Threading.Interlocked.Read(ref s_earthworkReads), System.Threading.Interlocked.Read(ref s_earthworkKnown));
        }
    }

    /// <summary>Each thread's working sets for <see cref="EarthworkAcross"/>: the plan's points, flat bounding-box grids for
    /// point lookup and fitted vertices (with <see cref="CellMap{T}"/> fallbacks for wide plans), and thread-local counter
    /// accumulators, cleared at generation end.</summary>
    private sealed class EarthworkScratch : GenerationScratch
    {
        internal const int MaxFlatGrid = 65536;
        internal const int MaxFlatVertices = 32768;

        /// <summary>The piece's points laid out once for the writer's fit, and the indices and squared distances of those near a vertex.</summary>
        public RoadTerrainModifier.FitPoints? Fit;
        public int[]? Near;
        public float[]? NearDistSq;
        /// <summary>Flat 2D bbox cell heads and intrusive next links (built in reverse index order so iteration is ascending).</summary>
        public int[]? CellHead;
        public int[]? CellNext;
        /// <summary>Flat 2D bbox vertex cache stamped with <see cref="VStampGen"/> to avoid per-call array clears.</summary>
        public (float written, float ground)[]? VCache;
        public int[]? VStamp;
        public int VStampGen;
        /// <summary>Fallback maps for plans whose bbox exceeds the flat-grid caps.</summary>
        public CellMap<List<int>>? Cells;
        public List<List<int>>? Filed;
        public Stack<List<int>>? Spare;
        public CellMap<(float written, float ground)>? Vertices;

        private long m_points, m_reads, m_calls, m_fits, m_known;
        private int m_counterGen = s_earthworkCounterGen;

        internal int[] EnsureCellHead(int size)
        {
            if (CellHead == null || CellHead.Length < size)
                CellHead = new int[System.Math.Min(MaxFlatGrid, System.Math.Max(size, System.Math.Max(64, 2 * (CellHead?.Length ?? 0))))];
            int[] head = CellHead;
            for (int i = 0; i < size; i++) head[i] = -1;
            return head;
        }

        internal int[] EnsureCellNext(int count)
        {
            if (CellNext == null || CellNext.Length < count)
                CellNext = new int[System.Math.Max(count, System.Math.Max(64, 2 * (CellNext?.Length ?? 0)))];
            return CellNext;
        }

        internal void PrepareVertices(int size, out (float written, float ground)[] cache, out int[] stamp, out int gen)
        {
            if (VStamp == null || VStamp.Length < size)
            {
                int alloc = System.Math.Min(MaxFlatVertices, System.Math.Max(size, System.Math.Max(256, 2 * (VStamp?.Length ?? 0))));
                VCache = new (float written, float ground)[alloc];
                VStamp = new int[alloc];
                VStampGen = 1;
            }
            else if (++VStampGen == int.MaxValue)
            {
                System.Array.Clear(VStamp, 0, VStamp.Length);
                VStampGen = 1;
            }
            cache = VCache!;
            stamp = VStamp;
            gen = VStampGen;
        }

        internal void Record(int measured, long fits, long knownDelta)
        {
            int gen = s_earthworkCounterGen;
            if (m_counterGen != gen) { m_points = m_reads = m_calls = m_fits = m_known = 0; m_counterGen = gen; }
            m_points += measured;
            m_reads += fits;
            m_fits += fits;
            m_known += knownDelta;
            if (++m_calls >= 4096) FlushCounters();
        }

        internal override void FlushCounters()
        {
            if (m_calls == 0) return;
            int gen = s_earthworkCounterGen;
            if (m_counterGen != gen) { m_points = m_reads = m_calls = m_fits = m_known = 0; m_counterGen = gen; return; }
            System.Threading.Interlocked.Add(ref s_earthworkPoints, m_points);
            System.Threading.Interlocked.Add(ref s_earthworkReads, m_reads);
            System.Threading.Interlocked.Add(ref s_earthworkKnown, m_known);
            System.Threading.Interlocked.Add(ref s_earthworkFits, m_fits);
            System.Threading.Interlocked.Add(ref s_earthworkCalls, m_calls);
            m_points = m_reads = m_calls = m_fits = m_known = 0;
        }

        internal override void Clear()
        {
            Fit = null;
            Near = null;
            NearDistSq = null;
            CellHead = null;
            CellNext = null;
            VCache = null;
            VStamp = null;
            VStampGen = 0;
            Cells = null;
            Filed = null;
            Spare = null;
            Vertices = null;
            m_points = m_reads = m_calls = m_fits = m_known = 0;
        }
    }

    [ThreadStatic] private static EarthworkScratch? t_earthwork;

    /// <summary>Calls of the earthwork measurement on this thread that the point named to be measured first decided: tests
    /// only, to show the oracle comparison reaches the case (EndPriceFirstTests).</summary>
    [ThreadStatic] internal static long FirstDecided;

    /// <summary>
    /// The one measurement of a planned piece's earthwork, for every rule that judges it (the earthwork cap on ordinary
    /// roads, <see cref="PastTerrainLimit(List{RoadSpatialGrid.PlannedPath}, float, List{Vector2})"/>, and on the way onto a
    /// location's landing, PlanWayIn through ShapeRefusal; the sway's no-more-earth comparison, RoadWiggle.NoMoreEarth): what the terrain
    /// writer will write against <paramref name="ground"/>. The writer writes the game's heightmap vertices (whole metres),
    /// each to the road's surface as it fits it from the piece's points (RoadTerrainModifier.WrittenAt: the line along the
    /// road, past an end its last stretch, blended into the ground past the flat core; before the game's clamp), and the
    /// ground between vertices is the mesh joining them (BuriedPieces.BetweenVertices). At each point the road's surface is
    /// read there: at every vertex within half its own width (<see cref="RoadSpatialGrid.PlannedPath.WidthAt"/>), short of the
    /// piece's ends (the vertices past its first or last point are the ground the writer blends it into, not its surface),
    /// and on the mesh at its centre and at both its edges, half its width to each side across its heading. A point is past
    /// <paramref name="cap"/> where any of them is (<see cref="PastTerrainLimit(float, float, float)"/>); <paramref name="past"/>
    /// is told each such point. Each vertex is fitted and its ground read once a call.
    /// </summary>
    internal static Earthwork EarthworkAcross(RoadSpatialGrid.PlannedPath plan, Func<Vector2, float> ground, float cap, Action<Vector2>? past = null)
        => EarthworkAcross(plan, ground, cap, past, null);

    /// <summary><see cref="EarthworkAcross(RoadSpatialGrid.PlannedPath, Func{Vector2, float}, float, Action{Vector2})"/> for a
    /// caller that wants only a verdict: it ends at the first point past the cap that <paramref name="decides"/> says
    /// decides it (true), so the points after it are not measured. The points measured and their verdicts are the same as
    /// the whole measurement's up to there; what it returns then covers only those.</summary>
    internal static Earthwork EarthworkAcross(RoadSpatialGrid.PlannedPath plan, Func<Vector2, float> ground, float cap, Action<Vector2>? past,
        Func<Vector2, bool>? decides) => EarthworkAcross(plan, ground, cap, past, decides, null);

    /// <summary>The same, for a caller whose verdict reads only the points <paramref name="judged"/> says (true): the others are
    /// not measured at all. A vertex's fit and ground do not depend on which points asked for it, so the judged points
    /// are measured exactly as the whole measurement measures them. A caller that expects one point to decide it names its index
    /// (<paramref name="askFirst"/>): it is measured before the others, so where it decides it none of the others is measured;
    /// the verdict is the same, a point's measure reading only the plan.</summary>
    internal static Earthwork EarthworkAcross(RoadSpatialGrid.PlannedPath plan, Func<Vector2, float> ground, float cap, Action<Vector2>? past,
        Func<Vector2, bool>? decides, Func<Vector2, bool>? judged, int askFirst = -1) =>
        EarthworkAcrossCore(plan.Points, plan.Heights, plan, 0f, ground, cap, past, decides, judged, null, stopOnFirstPast: false, askFirst);

    /// <summary>Zero-allocation verdict entry point for <see cref="EarthworkAcross(RoadSpatialGrid.PlannedPath, Func{Vector2, float}, float, Action{Vector2}, Func{Vector2, bool}, Func{Vector2, bool}, int)"/>:
    /// reads uniform-width <paramref name="points"/> and <paramref name="heights"/> directly with a per-index
    /// <paramref name="judgedMask"/>, stopping at the first point past <paramref name="cap"/>.</summary>
    internal static bool WithinEarthworkCap(List<Vector2> points, List<float> heights, float uniformWidth, Func<Vector2, float> ground,
        float cap, bool[] judgedMask, int askFirst = -1) =>
        EarthworkAcrossCore(points, heights, null, uniformWidth, ground, cap, null, null, null, judgedMask, stopOnFirstPast: true, askFirst).Past == 0;

    private static Earthwork EarthworkAcrossCore(List<Vector2> points, List<float> heights, RoadSpatialGrid.PlannedPath? plan, float uniformWidth,
        Func<Vector2, float> ground, float cap, Action<Vector2>? past, Func<Vector2, bool>? decides, Func<Vector2, bool>? judged,
        bool[]? judgedMask, bool stopOnFirstPast, int askFirst)
    {
        float worst = 0f, fill = 0f;
        int over = 0;
        int count = points.Count;
        if (t_earthwork == null || t_earthwork.Released) t_earthwork = new EarthworkScratch();
        EarthworkScratch scratch = t_earthwork;
        RoadRules rules = RoadRules.OfNetwork;
        float widestMargin = RoadTerrainModifier.WidestMargin(rules);
        WorldGenerator? groundWorld = ground.Target is WorldGround wg ? wg.World : null;
        RoadStairRuns.GroundScratch? groundScratch = groundWorld != null ? RoadStairRuns.FreshVertexReader(groundWorld) : null;

        float widest = 0f;
        float minPx = float.PositiveInfinity, maxPx = float.NegativeInfinity;
        float minPz = float.PositiveInfinity, maxPz = float.NegativeInfinity;
        float minRoadH = float.PositiveInfinity, maxRoadH = float.NegativeInfinity;
        if (plan == null)
        {
            widest = count > 0 ? uniformWidth : 0f;
            for (int i = 0; i < count; i++)
            {
                Vector2 p = points[i];
                float h = heights[i];
                if (p.x < minPx) minPx = p.x;
                if (p.x > maxPx) maxPx = p.x;
                if (p.y < minPz) minPz = p.y;
                if (p.y > maxPz) maxPz = p.y;
                if (h < minRoadH) minRoadH = h;
                if (h > maxRoadH) maxRoadH = h;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                Vector2 p = points[i];
                float h = heights[i];
                float w = plan.WidthAt(i);
                if (w > widest) widest = w;
                if (p.x < minPx) minPx = p.x;
                if (p.x > maxPx) maxPx = p.x;
                if (p.y < minPz) minPz = p.y;
                if (p.y > maxPz) maxPz = p.y;
                if (h < minRoadH) minRoadH = h;
                if (h > maxRoadH) maxRoadH = h;
            }
        }

        // The piece's points laid out once (RoadTerrainModifier.FitPoints): each vertex's fit reads those near it by index.
        RoadTerrainModifier.FitPoints fit = (scratch.Fit ??= new RoadTerrainModifier.FitPoints()).Set(points, heights, plan, uniformWidth, widestMargin);
        int[] near;
        float[] nearDistSq;
        if (scratch.Near == null || scratch.Near.Length < count)
        {
            int alloc = System.Math.Max(count, 2 * (scratch.Near?.Length ?? 0));
            near = scratch.Near = new int[alloc];
            nearDistSq = scratch.NearDistSq = new float[alloc];
        }
        else
        {
            near = scratch.Near;
            nearDistSq = scratch.NearDistSq!;
        }

        // Every point that can enter a vertex's fit is within the writer's reach of it (RoadTerrainModifier.FitReach of the
        // widest point: a superset, the fit itself leaves out those that do not reach); filed by cells that wide.
        float reach = RoadTerrainModifier.FitReach(widest, 0f, widestMargin), reachSq = reach * reach, cell = Mathf.Max(1f, reach);
        float[] fitX = fit.X, fitY = fit.Y, fitH = fit.H;
        // When every road point sits at one height, FitHeightAtVertex has zero gradient (TargetHeight == minRoadH), and RoadTarget
        // clamps between baseHeight and TargetHeight: any vertex within cap - 1e-4f of minRoadH is strictly within cap without fitting.
        bool finiteCap = cap > 1e-4f && !float.IsPositiveInfinity(cap);
        bool wholeFlat = stopOnFirstPast && finiteCap && count > 0 && minRoadH == maxRoadH;
        float safeCap = cap - 1e-4f;

        // Past a piece's end the road's surface ends: a vertex beyond its first or last point (across the line through it
        // square to the piece there), within the road's width of it, is the ground the writer blends it into.
        Vector2 first = count > 0 ? points[0] : default, last = count > 0 ? points[count - 1] : default;
        Vector2 back = count > 1 ? first - points[1] : default, on = count > 1 ? last - points[count - 2] : default;
        float firstWidth = count > 0 ? (plan != null ? plan.WidthAt(0) : uniformWidth) : 0f;
        float lastWidth = count > 0 ? (plan != null ? plan.WidthAt(count - 1) : uniformWidth) : 0f;
        float firstWidthSq = firstWidth * firstWidth, lastWidthSq = lastWidth * lastWidth;

        // Fast exact probe on askFirst's nearest vertex BEFORE building the spatial hash grid or clearing the vertex cache:
        // most failing landings in WithinEarthworkCap fail right at askFirst's centre vertex.
        bool hasPreProbe = false;
        int preX = 0, preZ = 0;
        (float written, float ground) preRes = default;
        long fits = 0, known = RoadStairRuns.VertexReadsKnown;
        if (stopOnFirstPast && askFirst >= 0 && askFirst < count
            && (judgedMask != null ? judgedMask[askFirst] : (judged == null || judged(points[askFirst]))))
        {
            Vector2 p0 = points[askFirst];
            float half0 = (plan != null ? plan.WidthAt(askFirst) : uniformWidth) * 0.5f;
            float halfSq0 = half0 * half0;
            int xMin0 = Mathf.CeilToInt(p0.x - half0), xMax0 = Mathf.FloorToInt(p0.x + half0);
            int zMin0 = Mathf.CeilToInt(p0.y - half0), zMax0 = Mathf.FloorToInt(p0.y + half0);
            int rx0 = Mathf.RoundToInt(p0.x), rz0 = Mathf.RoundToInt(p0.y);
            if (rx0 >= xMin0 && rx0 <= xMax0 && rz0 >= zMin0 && rz0 <= zMax0)
            {
                float rdx0 = rx0 - p0.x, rdz0 = rz0 - p0.y;
                if (rdx0 * rdx0 + rdz0 * rdz0 <= halfSq0)
                {
                    bool skip0 = false;
                    if (count > 1)
                    {
                        var v0 = new Vector2(rx0, rz0);
                        skip0 = (Vector2.Dot(v0 - first, back) > 0f && (v0 - first).sqrMagnitude < firstWidthSq)
                            || (Vector2.Dot(v0 - last, on) > 0f && (v0 - last).sqrMagnitude < lastWidthSq);
                    }
                    if (!skip0)
                    {
                        float vx0 = rx0, vz0 = rz0;
                        var v0 = new Vector2(vx0, vz0);
                        float under0 = groundScratch != null ? RoadStairRuns.GroundAtVertex(groundScratch, rx0, rz0, groundWorld!) : ground(v0);
                        float written0;
                        if (wholeFlat && FloatBits.Abs(minRoadH - under0) <= safeCap)
                        {
                            written0 = float.NaN;
                        }
                        else
                        {
                            int nearCount0 = 0;
                            float minNearH0 = float.PositiveInfinity, maxNearH0 = float.NegativeInfinity;
                            for (int k = 0; k < count; k++)
                            {
                                float ox = fitX[k] - vx0, oz = fitY[k] - vz0;
                                float distSq = ox * ox + oz * oz;
                                if (distSq <= reachSq)
                                {
                                    nearDistSq[nearCount0] = distSq;
                                    near[nearCount0++] = k;
                                    float hk = fitH[k];
                                    if (hk < minNearH0) minNearH0 = hk;
                                    if (hk > maxNearH0) maxNearH0 = hk;
                                }
                            }
                            if (nearCount0 == 0) written0 = under0;
                            else if (finiteCap && minNearH0 == maxNearH0 && FloatBits.Abs(minNearH0 - under0) <= safeCap) written0 = float.NaN;
                            else if (finiteCap)
                            {
                                fits++;
                                written0 = RoadTerrainModifier.WithinCapAt(fit, near, nearDistSq, nearCount0, v0, under0, cap, rules, minNearH0, out bool fb0);
                                if (fb0) written0 = RoadTerrainModifier.WithinCapFallback(fit, near, nearDistSq, nearCount0, v0, under0, cap, rules);
                            }
                            else
                            {
                                fits++;
                                written0 = RoadTerrainModifier.WrittenAt(fit, near, nearDistSq, nearCount0, v0, under0, rules);
                            }
                        }
                        if (!float.IsNaN(written0) && PastTerrainLimit(written0, under0, cap))
                        {
                            FirstDecided++;
                            scratch.Record(1, fits, RoadStairRuns.VertexReadsKnown - known);
                            return new Earthwork(0f, 0f, 1);
                        }
                        hasPreProbe = true;
                        preX = rx0; preZ = rz0;
                        preRes = (written0, under0);
                    }
                }
            }
        }

        int minCx = 0, maxCx = -1, minCz = 0, maxCz = -1, gridZ = 0;
        bool gridBuilt = false, useFlatGrid = false;
        int[]? cellHead = null, cellNext = null;
        CellMap<List<int>>? fallbackCells = null;
        void EnsureGrid()
        {
            if (gridBuilt || count == 0) return;
            gridBuilt = true;
            minCx = Mathf.FloorToInt(minPx / cell);
            maxCx = Mathf.FloorToInt(maxPx / cell);
            minCz = Mathf.FloorToInt(minPz / cell);
            maxCz = Mathf.FloorToInt(maxPz / cell);
            int gridX = maxCx - minCx + 1;
            gridZ = maxCz - minCz + 1;
            long gridSizeLong = (long)gridX * gridZ;
            if (gridSizeLong > 0 && gridSizeLong <= EarthworkScratch.MaxFlatGrid)
            {
                useFlatGrid = true;
                cellHead = scratch.EnsureCellHead((int)gridSizeLong);
                cellNext = scratch.EnsureCellNext(count);
                // Insert in reverse index order so walking head -> next visits indices in ascending order (bit-identical FitSums).
                for (int i = count - 1; i >= 0; i--)
                {
                    int slot = (Mathf.FloorToInt(fitX[i] / cell) - minCx) * gridZ + (Mathf.FloorToInt(fitY[i] / cell) - minCz);
                    cellNext[i] = cellHead[slot];
                    cellHead[slot] = i;
                }
            }
            else
            {
                fallbackCells = scratch.Cells ??= new CellMap<List<int>>();
                var filed = scratch.Filed ??= new List<List<int>>();
                var spare = scratch.Spare ??= new Stack<List<int>>();
                for (int f = 0; f < filed.Count; f++) { filed[f].Clear(); spare.Push(filed[f]); }
                filed.Clear();
                fallbackCells.Clear();
                for (int i = 0; i < count; i++)
                {
                    var key = new Vector2i(Mathf.FloorToInt(fitX[i] / cell), Mathf.FloorToInt(fitY[i] / cell));
                    if (!fallbackCells.TryGetValue(key, out List<int>? list)) { fallbackCells[key] = list = spare.Count > 0 ? spare.Pop() : new List<int>(); filed.Add(list); }
                    list.Add(i);
                }
            }
        }

        int minVx = 0, vGridX = 0, minVz = 0, vGridZ = 0, vStampGen = 0;
        bool useFlatVerts = false;
        (float written, float ground)[]? vCache = null;
        int[]? vStamp = null;
        CellMap<(float written, float ground)>? fallbackVertices = null;
        if (count > 0)
        {
            minVx = Mathf.FloorToInt(minPx - widest * 0.5f) - 1;
            int maxVx = Mathf.FloorToInt(maxPx + widest * 0.5f) + 2;
            minVz = Mathf.FloorToInt(minPz - widest * 0.5f) - 1;
            int maxVz = Mathf.FloorToInt(maxPz + widest * 0.5f) + 2;
            vGridX = maxVx - minVx + 1;
            vGridZ = maxVz - minVz + 1;
            long vGridSizeLong = (long)vGridX * vGridZ;
            if (vGridSizeLong > 0 && vGridSizeLong <= EarthworkScratch.MaxFlatVertices)
            {
                useFlatVerts = true;
                scratch.PrepareVertices((int)vGridSizeLong, out vCache, out vStamp, out vStampGen);
            }
            else
            {
                fallbackVertices = scratch.Vertices ??= new CellMap<(float written, float ground)>();
                fallbackVertices.Clear();
            }
        }

        if (hasPreProbe)
        {
            if (useFlatVerts)
            {
                uint ux = (uint)(preX - minVx), uz = (uint)(preZ - minVz);
                if (ux < (uint)vGridX && uz < (uint)vGridZ)
                {
                    int vSlot = (int)ux * vGridZ + (int)uz;
                    vCache![vSlot] = preRes;
                    vStamp![vSlot] = vStampGen;
                }
            }
            else if (fallbackVertices != null)
            {
                fallbackVertices[new Vector2i(preX, preZ)] = preRes;
            }
        }

        (float written, float ground) Vertex(int x, int z, bool exactOnly = false)
        {
            int vSlot = -1;
            float knownUnder = float.NaN;
            if (useFlatVerts)
            {
                uint ux = (uint)(x - minVx), uz = (uint)(z - minVz);
                if (ux < (uint)vGridX && uz < (uint)vGridZ)
                {
                    vSlot = (int)ux * vGridZ + (int)uz;
                    if (vStamp![vSlot] == vStampGen)
                    {
                        var cached = vCache![vSlot];
                        if (!exactOnly || !float.IsNaN(cached.written)) return cached;
                        knownUnder = cached.ground;
                    }
                }
                else
                {
                    if (fallbackVertices == null) { fallbackVertices = scratch.Vertices ??= new CellMap<(float written, float ground)>(); fallbackVertices.Clear(); }
                    if (fallbackVertices.TryGetValue(new Vector2i(x, z), out var knownVert))
                    {
                        if (!exactOnly || !float.IsNaN(knownVert.written)) return knownVert;
                        knownUnder = knownVert.ground;
                    }
                }
            }
            else if (fallbackVertices != null && fallbackVertices.TryGetValue(new Vector2i(x, z), out var knownVert))
            {
                if (!exactOnly || !float.IsNaN(knownVert.written)) return knownVert;
                knownUnder = knownVert.ground;
            }

            float vx = x, vz = z;
            var v = new Vector2(vx, vz);
            float under = !float.IsNaN(knownUnder) ? knownUnder
                : groundScratch != null ? RoadStairRuns.GroundAtVertex(groundScratch, x, z, groundWorld!) : ground(v);

            // Flat-road fast pass: every point sits at minRoadH, so TargetHeight == minRoadH and |Written - under| <= |minRoadH - under|.
            if (wholeFlat && !exactOnly && FloatBits.Abs(minRoadH - under) <= safeCap)
            {
                var safeRes = (float.NaN, under);
                if (vSlot >= 0) { vCache![vSlot] = safeRes; vStamp![vSlot] = vStampGen; }
                else if (fallbackVertices != null) fallbackVertices[new Vector2i(x, z)] = safeRes;
                return safeRes;
            }

            if (!gridBuilt) EnsureGrid();
            int nearCount = 0;
            float minNearH = float.PositiveInfinity, maxNearH = float.NegativeInfinity;
            int cx = Mathf.FloorToInt(vx / cell), cz = Mathf.FloorToInt(vz / cell);
            if (useFlatGrid)
            {
                int kx0 = cx - 1 > minCx ? cx - 1 : minCx;
                int kx1 = cx + 1 < maxCx ? cx + 1 : maxCx;
                int kz0 = cz - 1 > minCz ? cz - 1 : minCz;
                int kz1 = cz + 1 < maxCz ? cz + 1 : maxCz;
                for (int kx = kx0; kx <= kx1; kx++)
                {
                    int rowBase = (kx - minCx) * gridZ - minCz;
                    for (int kz = kz0; kz <= kz1; kz++)
                        for (int k = cellHead![rowBase + kz]; k >= 0; k = cellNext![k])
                        {
                            // (points[k] - v).sqrMagnitude, each part rounded where the vector and its square stored them, read
                            // from the fit's own copy of the points: the same to the bit.
                            float ox = fitX[k] - vx, oz = fitY[k] - vz;
                            float distSq = ox * ox + oz * oz;
                            if (distSq <= reachSq)
                            {
                                nearDistSq[nearCount] = distSq;
                                near[nearCount++] = k;
                                float hk = fitH[k];
                                if (hk < minNearH) minNearH = hk;
                                if (hk > maxNearH) maxNearH = hk;
                            }
                        }
                }
            }
            else if (fallbackCells != null)
            {
                for (int kx = cx - 1; kx <= cx + 1; kx++)
                    for (int kz = cz - 1; kz <= cz + 1; kz++)
                        if (fallbackCells.TryGetValue(new Vector2i(kx, kz), out List<int>? list))
                            for (int j = 0; j < list.Count; j++)
                            {
                                int k = list[j];
                                float ox = fitX[k] - vx, oz = fitY[k] - vz;
                                float distSq = ox * ox + oz * oz;
                                if (distSq <= reachSq)
                                {
                                    nearDistSq[nearCount] = distSq;
                                    near[nearCount++] = k;
                                    float hk = fitH[k];
                                    if (hk < minNearH) minNearH = hk;
                                    if (hk > maxNearH) maxNearH = hk;
                                }
                            }
            }

            if (stopOnFirstPast && !exactOnly && finiteCap)
            {
                if (nearCount == 0)
                {
                    var noInfRes = (under, under);
                    if (vSlot >= 0) { vCache![vSlot] = noInfRes; vStamp![vSlot] = vStampGen; }
                    else if (fallbackVertices != null) fallbackVertices[new Vector2i(x, z)] = noInfRes;
                    return noInfRes;
                }
                if (minNearH == maxNearH && FloatBits.Abs(minNearH - under) <= safeCap)
                {
                    var safeRes = (float.NaN, under);
                    if (vSlot >= 0) { vCache![vSlot] = safeRes; vStamp![vSlot] = vStampGen; }
                    else if (fallbackVertices != null) fallbackVertices[new Vector2i(x, z)] = safeRes;
                    return safeRes;
                }
                fits++;
                float capWritten = RoadTerrainModifier.WithinCapAt(fit, near, nearDistSq, nearCount, v, under, cap, rules, minNearH, out bool needsFallback);
                if (needsFallback)
                    capWritten = RoadTerrainModifier.WithinCapFallback(fit, near, nearDistSq, nearCount, v, under, cap, rules);
                var capRes = (capWritten, under);
                if (vSlot >= 0) { vCache![vSlot] = capRes; vStamp![vSlot] = vStampGen; }
                else if (fallbackVertices != null) fallbackVertices[new Vector2i(x, z)] = capRes;
                return capRes;
            }

            fits++;
            var res = (RoadTerrainModifier.WrittenAt(fit, near, nearDistSq, nearCount, v, under, rules), under);
            if (vSlot >= 0) { vCache![vSlot] = res; vStamp![vSlot] = vStampGen; }
            else if (fallbackVertices != null) fallbackVertices[new Vector2i(x, z)] = res;
            return res;
        }

        bool Judge(float written, float under)
        {
            worst = Mathf.Max(worst, FloatBits.Abs(written - under));
            fill = Mathf.Max(fill, written - under);
            return PastTerrainLimit(written, under, cap);
        }
        int measured = 0;
        // Measures point i; true where it decides the call (past the cap, and decides says it decides it).
        bool Measure(int i)
        {
            if (judgedMask != null) { if (!judgedMask[i]) return false; }
            else if (judged != null && !judged(points[i])) return false;
            Vector2 p = points[i];
            measured++;
            float half = (plan != null ? plan.WidthAt(i) : uniformWidth) * 0.5f;
            float halfSq = half * half;
            bool checkFirst = false, checkLast = false;
            if (count > 1)
            {
                float fr = firstWidth + half + 1e-3f;
                float dfx = p.x - first.x, dfz = p.y - first.y;
                checkFirst = dfx * dfx + dfz * dfz < fr * fr;
                float lr = lastWidth + half + 1e-3f;
                float dlx = p.x - last.x, dlz = p.y - last.y;
                checkLast = dlx * dlx + dlz * dlz < lr * lr;
            }
            bool isPast = false;
            // Every vertex under its surface.
            int xMin = Mathf.CeilToInt(p.x - half), xMax = Mathf.FloorToInt(p.x + half);
            int zMin = Mathf.CeilToInt(p.y - half), zMax = Mathf.FloorToInt(p.y + half);
            if (stopOnFirstPast)
            {
                // Probe the vertex nearest p first: a point past the cap most often fails at its centre.
                int rx = Mathf.RoundToInt(p.x), rz = Mathf.RoundToInt(p.y);
                if (rx >= xMin && rx <= xMax && rz >= zMin && rz <= zMax)
                {
                    float rdx = rx - p.x, rdz = rz - p.y;
                    if (rdx * rdx + rdz * rdz <= halfSq)
                    {
                        bool skip = false;
                        if (checkFirst || checkLast)
                        {
                            var v = new Vector2(rx, rz);
                            skip = (checkFirst && Vector2.Dot(v - first, back) > 0f && (v - first).sqrMagnitude < firstWidthSq)
                                || (checkLast && Vector2.Dot(v - last, on) > 0f && (v - last).sqrMagnitude < lastWidthSq);
                        }
                        if (!skip)
                        {
                            var (rw, ru) = Vertex(rx, rz);
                            if (!float.IsNaN(rw) && PastTerrainLimit(rw, ru, cap)) { over++; return true; }
                        }
                    }
                }
            }
            bool anyNearCap = false;
            for (int x = xMin; x <= xMax; x++)
                for (int z = zMin; z <= zMax; z++)
                {
                    float dx = x - p.x, dz = z - p.y;
                    if (dx * dx + dz * dz > halfSq) continue;
                    if (checkFirst || checkLast)
                    {
                        var v = new Vector2(x, z);
                        if ((checkFirst && Vector2.Dot(v - first, back) > 0f && (v - first).sqrMagnitude < firstWidthSq)
                            || (checkLast && Vector2.Dot(v - last, on) > 0f && (v - last).sqrMagnitude < lastWidthSq))
                            continue;
                    }
                    var (written, under) = Vertex(x, z);
                    if (stopOnFirstPast)
                    {
                        if (!float.IsNaN(written))
                        {
                            float diff = FloatBits.Abs(written - under);
                            if (diff > cap) { over++; return true; }
                            if (diff > cap - 1e-4f) anyNearCap = true;
                        }
                    }
                    else if (Judge(written, under))
                    {
                        isPast = true;
                    }
                }
            // Its centre and both edges, on the mesh between the vertices round each.
            // BetweenVertices only reads 3 of the 4 cell corners (lower triangle when fx + fz <= 1, upper otherwise);
            // skip the unused corner and skip j == 0 when stopOnFirstPast already proved all 4 surrounding disc vertices
            // strictly within cap (convex combination cannot exceed max corner |written - under|).
            bool skipCentre = stopOnFirstPast && !(checkFirst || checkLast) && halfSq >= 2.0f && !anyNearCap;
            Vector2 direction = points[Mathf.Min(i + 1, count - 1)] - points[Mathf.Max(i - 1, 0)];
            Vector2 side = new Vector2(-direction.y, direction.x).normalized * half;
            for (int j = -1; j <= 1; j++)
            {
                if (j == 0 && skipCentre) continue;
                Vector2 q = p + side * j;
                int x0 = Mathf.FloorToInt(q.x), z0 = Mathf.FloorToInt(q.y);
                float fx = q.x - x0, fz = q.y - z0;
                float written, under;
                if (fx + fz <= 1f)
                {
                    var c00 = Vertex(x0, z0);
                    var c10 = Vertex(x0 + 1, z0);
                    var c01 = Vertex(x0, z0 + 1);
                    if (stopOnFirstPast)
                    {
                        bool s00 = float.IsNaN(c00.written) || FloatBits.Abs(c00.written - c00.ground) <= cap - 1e-4f;
                        bool s10 = float.IsNaN(c10.written) || FloatBits.Abs(c10.written - c10.ground) <= cap - 1e-4f;
                        bool s01 = float.IsNaN(c01.written) || FloatBits.Abs(c01.written - c01.ground) <= cap - 1e-4f;
                        if (s00 && s10 && s01) continue;
                        if (float.IsNaN(c00.written)) c00 = Vertex(x0, z0, exactOnly: true);
                        if (float.IsNaN(c10.written)) c10 = Vertex(x0 + 1, z0, exactOnly: true);
                        if (float.IsNaN(c01.written)) c01 = Vertex(x0, z0 + 1, exactOnly: true);
                    }
                    written = BuriedPieces.BetweenVertices(fx, fz, c00.written, c10.written, c01.written, 0f);
                    under = BuriedPieces.BetweenVertices(fx, fz, c00.ground, c10.ground, c01.ground, 0f);
                }
                else
                {
                    var c10 = Vertex(x0 + 1, z0);
                    var c01 = Vertex(x0, z0 + 1);
                    var c11 = Vertex(x0 + 1, z0 + 1);
                    if (stopOnFirstPast)
                    {
                        bool s10 = float.IsNaN(c10.written) || FloatBits.Abs(c10.written - c10.ground) <= cap - 1e-4f;
                        bool s01 = float.IsNaN(c01.written) || FloatBits.Abs(c01.written - c01.ground) <= cap - 1e-4f;
                        bool s11 = float.IsNaN(c11.written) || FloatBits.Abs(c11.written - c11.ground) <= cap - 1e-4f;
                        if (s10 && s01 && s11) continue;
                        if (float.IsNaN(c10.written)) c10 = Vertex(x0 + 1, z0, exactOnly: true);
                        if (float.IsNaN(c01.written)) c01 = Vertex(x0, z0 + 1, exactOnly: true);
                        if (float.IsNaN(c11.written)) c11 = Vertex(x0 + 1, z0 + 1, exactOnly: true);
                    }
                    written = BuriedPieces.BetweenVertices(fx, fz, 0f, c10.written, c01.written, c11.written);
                    under = BuriedPieces.BetweenVertices(fx, fz, 0f, c10.ground, c01.ground, c11.ground);
                }
                if (Judge(written, under))
                {
                    if (stopOnFirstPast) { over++; return true; }
                    isPast = true;
                }
            }
            if (isPast)
            {
                over++;
                past?.Invoke(p);
                if (stopOnFirstPast || (decides != null && decides(p))) return true;
            }
            return false;
        }
        // The point the caller expects to decide it (askFirst) is measured before the others; every point is still measured
        // once and as in index order (a vertex's fit and ground do not depend on which points asked for it).
        bool firstDecides = askFirst >= 0 && askFirst < count && Measure(askFirst);
        if (firstDecides) FirstDecided++;
        for (int i = 0; i < count && !firstDecides; i++)
            if (i != askFirst && Measure(i)) break;
        scratch.Record(measured, fits, RoadStairRuns.VertexReadsKnown - known);
        return new Earthwork(worst, fill, over);
    }

    /// <summary>Furthest a stretch may be held to a road already laid from its own profile before the
    /// road is re-routed round it (<see cref="HeldOffProfile"/>): two junction steps.</summary>
    public const float HoldPullLimit = 3f;
    private static int m_pullReroutes;

    /// <summary>Most fill a stretch held to a road already laid may stand on: past it the junction is a
    /// ridge across the slope, refused like earthwork past the cap (re-routed first). At 832,4359 a stretch
    /// held 4.5-4.7 m over the ground was an awkward junction earthwork ridge.</summary>
    public const float JunctionFillLimit = 4f;

    /// <summary>Points of <paramref name="plans"/> whose writer's reach (ManualRoads.ReachedBy) touches a zone the network goes
    /// round (<see cref="NetworkCutoff.Protected"/>); each goes in <paramref name="where"/>. What the re-routes round deep
    /// earthwork go round too, so a road the search led along a protected border at its reach, and its shaping moved closer,
    /// is searched again round it rather than refused by the final check (<see cref="WritesProtected"/>), which judges the
    /// whole footprint once the road is planned.</summary>
    private static int IntoProtected(List<RoadSpatialGrid.PlannedPath> plans, List<Vector2>? where)
    {
        if (!NetworkCutoff.AvoidsAny) return 0;
        int count = 0;
        var zones = new HashSet<Vector2s>();
        foreach (RoadSpatialGrid.PlannedPath plan in plans)
            for (int i = 0; i < plan.Points.Count; i++)
            {
                zones.Clear();
                ManualRoads.ReachedBy(plan.Points[i], plan.WidthAt(i), zones);
                if (NetworkCutoff.Protected(zones).Count == 0) continue;
                count++;
                where?.Add(plan.Points[i]);
            }
        return count;
    }

    private static int HeldRidges(List<RoadSpatialGrid.PlannedPath> plans, List<Vector2>? where) =>
        CountJunctions(plans, j => j.Fill > JunctionFillLimit, j => j.FillAt, where);

    /// <summary>Stretches of <paramref name="plans"/> held to a road already laid more than
    /// <see cref="HoldPullLimit"/> off their own profile (<see cref="RoadSpatialGrid.Junction.Pull"/>); each one's point of
    /// greatest pull goes in <paramref name="where"/>.</summary>
    private static int HeldOffProfile(List<RoadSpatialGrid.PlannedPath> plans, List<Vector2> where) =>
        CountJunctions(plans, j => FloatBits.Abs(j.Pull) > HoldPullLimit, j => j.PullAt, where);

    /// <summary>The junctions of <paramref name="plans"/> that are <paramref name="past"/> a limit; each one's point of that
    /// measurement (<paramref name="at"/>) goes in <paramref name="where"/>.</summary>
    private static int CountJunctions(List<RoadSpatialGrid.PlannedPath> plans, Func<RoadSpatialGrid.Junction, bool> past,
        Func<RoadSpatialGrid.Junction, Vector2> at, List<Vector2>? where)
    {
        int count = 0;
        foreach (var plan in plans)
            if (plan.Junctions != null)
                foreach (var j in plan.Junctions)
                    if (past(j)) { count++; where?.Add(at(j)); }
        return count;
    }

    /// <summary>The road searched and planned again, with the pathfinder's
    /// current penalties; null when it does not route or build. <paramref name="startRadius"/> and <paramref name="endRadius"/>:
    /// the locations' radii as the road asked for them; the keep-out edges are derived from this search's own snapped path
    /// (<see cref="PlanSearchedPath"/>). <paramref name="startAim"/> and <paramref name="endAim"/>:
    /// the doors the road's own search ended at (<see cref="DoorsOf"/>; null where it searched to the location), the re-route's
    /// ends there (<paramref name="pathStart"/>, <paramref name="pathEnd"/>) as the road's. <paramref name="joinedThrough"/>: as the road's own search
    /// (<see cref="GenerateRoad(Vector2, float, Vector2, float, float, string?, List{Vector2}?, Vector2?)"/>).</summary>
    internal static (List<Vector2> path, List<RoadCrossing> crossings, List<RoadSpatialGrid.PlannedPath> plans, List<RoadStairSpan> stairs, bool startAtLocation, bool endAtLocation, RoadPlan plan)? Replan(
        RoadPathfinder finder, Vector2 pathStart, Vector2 pathEnd, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, float width, Vector2? startAim, Vector2? endAim, bool startReached, bool endReached,
        RoadRules rules, Vector2? joinedThrough = null, int? iterationLimit = null)
    {
        PlacedLocation? startLocation = startRadius > 0f && PlacedLocations.TryGetReady(startCenter, out PlacedLocation s0) ? s0 : null;
        PlacedLocation? endLocation = endRadius > 0f && PlacedLocations.TryGetReady(endCenter, out PlacedLocation s1) ? s1 : null;
        bool startPlaced = startLocation != null, endPlaced = endLocation != null;
        RoadLocationProtection.Targets searchLocations;
        List<Vector2>? path;
        ReverseChoice? choice = null;
        if (t_reverseJoin is ReverseJoinContext rev)
        {
            searchLocations = rev.IsLandingTier && rev.Placed != null
                ? new RoadLocationProtection.Targets(rev.Placed.Centre, null, into: rev.Placed.Centre)
                : new RoadLocationProtection.Targets(SearchedInto(startCenter, startRadius, width, startPlaced, rev.RingUsesDoors), null);
            path = finder.FindPathToNetwork(rev.SearchStarts, RoadPathfinder.CellSize, rev.IsServed, rev.Hints, rev.TargetAllowed, searchLocations, rev.InsideDeparture, iterationLimit);
            if (path == null || path.Count < 2) return null;
            int picked = Math.Max(0, Math.Min(finder.LastStartIndex, rev.Starts.Length - 1));
            choice = new ReverseChoice(rev.Starts[picked].At, rev.Starts[picked].Shape, path[path.Count - 1]);
            endCenter = choice.Value.End;
        }
        else
        {
            searchLocations = new RoadLocationProtection.Targets(SearchedInto(startCenter, startRadius, width, startPlaced, startAim.HasValue),
                SearchedInto(endCenter, endRadius, width, endPlaced, endAim.HasValue));
            path = finder.FindPath(pathStart, pathEnd, iterationLimit, searchLocations, joinedThrough, SearchStats.Building);
            if (path == null || path.Count < 2) return null;
        }
        // A reversed join's re-route is planned with its own choice (its start's shape, the junction it joins at), and the choice
        // of the plan the road keeps so far is put back: the caller may not take this re-route (GenerateRoadCore applies the
        // kept plan's, RoadPlan.Reverse).
        RoadPlan planned;
        if (choice is ReverseChoice chosen && t_reverseJoin is ReverseJoinContext chooser)
        {
            ReverseChoice before = chooser.Chosen;
            Vector2? joiningBefore = t_joiningAt;
            ChooseReverse(chooser, chosen);
            try
            {
                planned = PlanSearchedPath(finder, path, startCenter, startRadius, endCenter, endRadius,
                    startPlaced, endPlaced, startReached, endReached, width, searchLocations, rules);
            }
            finally
            {
                ChooseReverse(chooser, before);
                t_joiningAt = joiningBefore;
            }
            planned.Reverse = chosen;
        }
        else planned = PlanSearchedPath(finder, path, startCenter, startRadius, endCenter, endRadius,
            startPlaced, endPlaced, startReached, endReached, width, searchLocations, rules);
        return planned.Stop != PlanStop.Planned || planned.Plans == null ? null
            : (planned.Path, planned.Crossings, planned.Plans, planned.Stairs, planned.StartAtLocation, planned.EndAtLocation, planned);
    }

    /// <summary>Where <see cref="PlanFromPath"/> stopped.</summary>
    internal enum PlanStop
    {
        /// <summary>Planned, or refused by the planner (<see cref="RoadPlan.Plans"/> null; its refusal in RoadSpatialGrid.LastRefusal).</summary>
        Planned,
        /// <summary>Nothing left between the two footprints once trimmed.</summary>
        NothingBetween,
        /// <summary>A staircase could not be laid on <see cref="RoadPlan.Path"/>.</summary>
        Staircase,
        /// <summary>Something the road needed was not prepared.</summary>
        Preparation,
        /// <summary>A second road at a Location already served whose stub dropped onto a way in there (<see cref="DropStubs"/>,
        /// <see cref="LocationWaysIn.OnAWayIn"/>), its other end reached too: a duplicate, dropped (<see cref="GenerateRoad"/>).
        /// With its other end not reached the road is planned from the junction instead.</summary>
        Duplicate,
    }

    /// <summary>Why a second road at a Location already served is not built (<see cref="PlanStop.Duplicate"/>).</summary>
    internal const string DuplicateRefusal = "a second road onto the way in already serving its location";

    /// <summary><see cref="DuplicateRefusal"/> as said of a road: naming the Location already served at <paramref name="served"/>
    /// (the island's edge point where none is there), not the road's other end.</summary>
    internal static string DuplicateOfRefusal(Vector2 served) => FormattableString.Invariant(
        $"{DuplicateRefusal}, {LocationPrefabLevelling.PrefabAt(served) ?? "the island's start"} ({served.x:F1}, {served.y:F1})");

    /// <summary>A searched path made a road: what <see cref="PlanFromPath"/> returns.</summary>
    internal sealed class RoadPlan
    {
        public PlanStop Stop;
        /// <summary>The searched path once snapped onto the network (<see cref="PlanSearchedPath"/>), before any trim: the route
        /// a search again is compared with (RoadRetries.SameAsBeforeBan).</summary>
        public List<Vector2> Snapped = new();
        /// <summary>The keep-out edges the road was trimmed to (<see cref="KeepOutEdge"/> and an off-level stand-off,
        /// on the snapped path's bearing), derived from the radii asked for; an end that is no location keeps its radius.</summary>
        public float StartEdge, EndEdge;
        public List<Vector2> Path = new();
        public List<RoadCrossing> Crossings = new();
        public List<RoadStairSpan> Stairs = new();
        public List<RoadSpatialGrid.PlannedPath>? Plans;
        public bool StartAtLocation, EndAtLocation;
        /// <summary>A crossing whose end cannot be met (StructureEnds.MeetEnds), or whose treatment or adjoining road piece
        /// cannot be planned, with its searched moves (<see cref="RoadCrossing.Searched"/>). Kept through treatment exhaustion
        /// so the search can go round it; <see cref="Plans"/> then null.</summary>
        public RoadCrossing? Unmet;
        /// <summary>The feet its staircases were laid with their stair added, by their foot's path point (StairPlan.FootRaisedAt;
        /// <see cref="WithStairsAdded{T}"/>); null for none.</summary>
        public IReadOnlyCollection<Vector2>? StairsAddedAt;
        /// <summary>A reversed join's choice this plan was planned with (<see cref="ReverseChoice"/>); null for any other road.</summary>
        public ReverseChoice? Reverse;
        /// <summary>The pairs its crossings' ends were met as (StructureEnds.PairCombinations: by StructureEnds.PairKey, how many
        /// combinations each pair had), for a retry at its commit (GenerateRoadCore's finished-ground end refusal); null for none.</summary>
        public Dictionary<(Vector2 from, Vector2 to), int>? Pairs;
        /// <summary>This road planned again from the same inputs, no search, with the feet at the given path points laid with
        /// their stair added (<see cref="WithStairsAdded{T}"/>): set by <see cref="PlanCandidate"/>, wrapped by
        /// <see cref="PlanSearchedPath"/>.</summary>
        public Func<IReadOnlyCollection<Vector2>, RoadPlan>? LayAgain;
        /// <summary>This road planned again from the same inputs, no search, with the given shallow fords' treatments refused at their
        /// sites from the first attempt (<see cref="EachTreatment"/>: each the detector's next eligible style): a road refused at its
        /// commit at a ford it wades (<see cref="WadedFordAt"/>). Set by <see cref="PlanCandidate"/>, wrapped by <see cref="PlanSearchedPath"/>.</summary>
        public Func<IReadOnlyList<(Vector2 site, FordStyle style)>, RoadPlan>? TreatAgain;
        /// <summary>Where <see cref="Stop"/> is <see cref="PlanStop.Duplicate"/>: the Location already served, and where on its way
        /// in the road's stub dropped. Only the road's own plan flags the road with it (GenerateRoadCore); a trial, a re-route or
        /// a lay again is discarded with it.</summary>
        public (Vector2 location, Vector2 wayIn)? DuplicateOf;
        /// <summary>What its staircases' lay ended on where they could not be laid (RoadStairRuns.Lay), or a staircase refused across
        /// its road once planned (RoadStairRuns.Refuse): set with each lay, null where it laid; read where <see cref="Stop"/> is
        /// <see cref="PlanStop.Staircase"/> (the stretch the road's next search closes to stairs, GenerateRoadCore).</summary>
        public RoadStairRuns.LayRefusal? StairsRefused;
        /// <summary>Whether its staircases were not laid because the layout their lay ended on ran out of its search allowance (not
        /// reached, StairPlan.OutOfBudget, on <see cref="StairsRefused"/>), read where <see cref="Stop"/> is
        /// <see cref="PlanStop.Staircase"/> (a manual road's refusal, ManualRoads.BudgetSaid).</summary>
        public bool StairsOutOfBudget => StairsRefused?.Plan is { Reached: false, OutOfBudget: true };
    }

    /// <summary>Why a road is refused where a crossing on it has an end no way of meeting reaches.</summary>
    internal const string EndNotMet = "a bridge end the road does not meet";

    /// <summary>
    /// The one entry from a searched path to a planned road, for every road whose route a search found: the generator's
    /// (GenerateRoadCore), its re-routes (<see cref="Replan"/>) and a manual road's marked legs (ManualRoads.Prepare). Its
    /// stages, in order: the path snapped onto the network nearby (<see cref="SnapToNetwork"/>, with the
    /// <paramref name="locations"/> the search left and entered), before any crossing, staircase or junction is planned on it;
    /// the keep-out edges derived from the radii asked for (<paramref name="startRadius"/>, <paramref name="endRadius"/>) on
    /// the snapped path's bearing (<see cref="KeepOutEdge"/>, <see cref="OffLevelStandOff"/>); the planning pipeline
    /// (<see cref="PlanFromPath"/>); and, for a road through <paramref name="marks"/>, whether the planned road keeps to them
    /// (<see cref="WaypointRefusal"/>), else it is refused with the reason (<see cref="RoadPlan.Plans"/> null). The one owner of
    /// the searched path's stage order (docs/OWNERS.md).
    /// </summary>
    internal static RoadPlan PlanSearchedPath(RoadPathfinder finder, List<Vector2> path, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width,
        RoadLocationProtection.Targets locations, RoadRules rules, IReadOnlyList<Vector2>? marks = null)
    {
        var moves = new List<(Vector2 from, Vector2 to)>();
        path = SnapToNetwork(path, finder.Rules, width, locations: locations, moves: moves)!;
        var snapped = new List<Vector2>(path);
        // The search's stair steps move with the waypoints they were bought between (an end the snap moved, where it went), so
        // every stage after reads them on the road as snapped (RoadStairRuns.Find, the humps, the kept jumps): a road searched
        // beside another's staircase is snapped onto it, its steps with it, and meets that staircase as its own stretch
        // (RoadStairRuns.WalkedRun), as the run ends are read through the snap (RoadStairRuns.IsRunEnd). The dry viaducts it
        // bought move the same way (DvergrViaduct.AddJumps finds them on the snapped path); a river jump's banks stay where the
        // search put them (the snap keeps them, SnapToNetwork).
        MoveBoughtWithTheSnap(finder, moves);
        // On the bearing the trim cuts the path on, where it crosses the ring (not the search's own end, the centre).
        // A reversed join starting inside a placed Location's own door or landing (Tiers 1-3) is not trimmed at the outer ring.
        bool reverseInside = t_reverseJoin is { IsLandingTier: true, Placed: not null };
        float startOut = !reverseInside && startRadius > 0f ? OffLevelStandOff(startCenter, startRadius, RingCrossing(path, startCenter, KeepOutEdge(startCenter, startRadius, width), true), rules) : 0f;
        float endOut = endRadius > 0f ? OffLevelStandOff(endCenter, endRadius, RingCrossing(path, endCenter, KeepOutEdge(endCenter, endRadius, width), false), rules) : 0f;
        float startEdge = reverseInside ? 0f : startRadius, endEdge = endRadius;
        if (!reverseInside && startRadius > 0f) startEdge = KeepOutEdge(startCenter, startRadius, width) + startOut;
        if (endRadius > 0f) endEdge = KeepOutEdge(endCenter, endRadius, width) + endOut;
        RoadPlan Finished(RoadPlan planned)
        {
            (planned.Snapped, planned.StartEdge, planned.EndEdge) = (snapped, startEdge, endEdge);
            if (marks != null && planned.Plans != null && WaypointRefusal(planned.Plans, marks, width, out Vector2 mark) is string why)
            {
                planned.Plans = null;
                RoadSpatialGrid.LastRefusal = why;
                RoadSpatialGrid.RefusedAt = mark;
            }
            // Laid again (WithStairsAdded) as it was planned here: snapped, its edges and its marks kept to.
            if (planned.LayAgain is Func<IReadOnlyCollection<Vector2>, RoadPlan> again) planned.LayAgain = set => Finished(again(set));
            if (planned.TreatAgain is Func<IReadOnlyList<(Vector2 site, FordStyle style)>, RoadPlan> treat) planned.TreatAgain = refused => Finished(treat(refused));
            return planned;
        }
        return Finished(PlanFromPath(finder, path, startCenter, startEdge, endCenter, endEdge,
            startPlaced, endPlaced, startReached, endReached, width, rules, startRadius, endRadius));
    }

    /// <summary>What <paramref name="finder"/>'s search bought between waypoints, moved where the snap (<paramref name="moves"/>,
    /// from <see cref="SnapToNetwork"/>) moved those waypoints: its stair steps and its dry viaduct jumps
    /// (<see cref="MoveWithTheSnap"/>); a jump over a river (RoadCrossingDetector.SegmentCrossesRiver, the snap's own test of
    /// a river jump) keeps its banks where the search put them.</summary>
    internal static void MoveBoughtWithTheSnap(RoadPathfinder finder, IReadOnlyList<(Vector2 from, Vector2 to)> moves)
    {
        if (moves.Count == 0) return;
        MoveWithTheSnap(finder.LastStairSteps, moves);
        var jumps = finder.LastViaductJumps;
        var world = GenerationWorld;
        for (int k = 0; k < jumps.Count; k++)
        {
            if (world != null && RoadCrossingDetector.SegmentCrossesRiver(jumps[k].from, jumps[k].to, world)) continue;
            var one = new List<(Vector2 from, Vector2 to)> { jumps[k] };
            MoveWithTheSnap(one, moves);
            jumps[k] = one[0];
        }
    }

    /// <summary>The steps in <paramref name="steps"/> with each end the snap moved (<paramref name="moves"/>, from
    /// <see cref="SnapToNetwork"/>) where it went.</summary>
    internal static void MoveWithTheSnap(List<(Vector2 from, Vector2 to)> steps, IReadOnlyList<(Vector2 from, Vector2 to)> moves)
    {
        if (moves.Count == 0) return;
        Vector2 Moved(Vector2 p)
        {
            foreach (var (from, to) in moves) if (from == p) return to;
            return p;
        }
        for (int k = 0; k < steps.Count; k++) steps[k] = (Moved(steps[k].from), Moved(steps[k].to));
    }

    /// <summary>Why a road planned through <paramref name="marks"/> (a manual road's waypoints) does not keep to them, and
    /// the mark it left (<paramref name="at"/>); null where it keeps to every one. A mark is a constraint on the shared
    /// pipeline, not a held point: the network snap or a turning landing may move the road off it, but a planned point
    /// stays within twice the road's width of every mark, else the road is refused. Read on the whole planned road, the
    /// network it shares included. The one owner of a marked road's waypoint tolerance (docs/OWNERS.md).</summary>
    internal static string? WaypointRefusal(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<Vector2> marks, float width, out Vector2 at)
    {
        foreach (var point in marks)
            if (!plans.Any(p => p.Points.Any(q => Vector2.Distance(point, q) <= width * 2f)))
            {
                at = point;
                return $"the road cannot stay within {width * 2f:F0} m of waypoint {point}; move that mark";
            }
        at = default;
        return null;
    }

    /// <summary>
    /// The verdicts of the approach trials (<see cref="PlanFromPath"/>'s: the whole road with an approach a candidate proposes,
    /// <see cref="PlanCandidate"/> then <see cref="RoadRefusal"/>) made while the road being generated on this thread is
    /// planned, by what each reads (<see cref="ApproachTrial"/>). Valid for one road: nothing is stored while it is planned
    /// (<see cref="GenerateRoadCore"/> stores nothing before its last checks pass, and each search again returns the one it
    /// makes; a trial stores nothing), and the key holds the island's network version besides, which every store moves on.
    /// Null outside a road (<see cref="OneRoad"/>).
    /// </summary>
    [System.ThreadStatic] private static Dictionary<ApproachTrial, bool>? t_trials;

    private static int m_trialsRepeated;
    /// <summary>Approach trials decided as they were from the road's own (<see cref="t_trials"/>) this generation.</summary>
    internal static int TrialsRepeated => m_trialsRepeated;

    /// <summary>The trials of one road: begun by its outermost <see cref="GenerateRoadCore"/> (a search again is another call
    /// of it, within), forgotten as that call ends.</summary>
    internal static RoadTrials OneRoad()
    {
        if (t_trials != null) return default;
        t_trials = new Dictionary<ApproachTrial, bool>();
        return new RoadTrials(true);
    }

    internal readonly struct RoadTrials : IDisposable
    {
        private readonly bool m_began;
        public RoadTrials(bool began) => m_began = began;
        public void Dispose()
        {
            if (!m_began) return;
            t_trials = null;
        }
    }

    /// <summary>
    /// What one approach trial reads, compared bit for bit: its key among its road's trials (<see cref="t_trials"/>). The road
    /// it plans and every other argument of <see cref="PlanCandidate"/>; of its search (the finder), the stair steps it bought
    /// and whether it lays fords, bridges and stairs; and what else the planning reads as it stands: the world, the island's
    /// network (<see cref="IslandNetworkVersion"/>), the zones it goes round (NetworkCutoff.PlanningStamp), the staircases' ground (RoadStairRuns.GroundGeneration), the ledge price
    /// setting (StairLayout.UnpricedLedge) and the road shaper's switches (RoadSpatialGrid.SuppressWiggle, RoadSwitchbacks'
    /// SuppressFillets, SuppressSwitchbacks, SuppressBends, LeastBends: off at every trial, set and put back within a plan).
    /// The settings a generation keeps (the caps, the width) do not change within one road.
    /// </summary>
    internal sealed class ApproachTrial : IEquatable<ApproachTrial>
    {
        public readonly RoadPathfinder Finder;
        public readonly Vector2[] Road;
        public readonly (Vector2 from, Vector2 to)[] Steps;
        public readonly bool Fords, Bridges, Stairs;
        public readonly Vector2 StartCenter;
        public readonly float StartRadius;
        public readonly Vector2 EndCenter;
        public readonly float EndRadius;
        public readonly bool StartPlaced, EndPlaced, StartReached, EndReached;
        public readonly float Width;
        public readonly WorldGenerator? World;
        public readonly int Network, Ground;
        public readonly object Planning;
        public readonly bool UnpricedLedge;
        public readonly int Shaping;
        private readonly int m_hash;

        internal ApproachTrial(RoadPathfinder finder, IReadOnlyList<Vector2> road, IReadOnlyList<(Vector2 from, Vector2 to)> steps,
            bool fords, bool bridges, bool stairs, Vector2 startCenter, float startRadius, Vector2 endCenter, float endRadius,
            bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width, WorldGenerator? world, int network,
            object planning, int ground, bool unpricedLedge, int shaping)
        {
            (Finder, Road, Steps, Fords, Bridges, Stairs) = (finder, road.ToArray(), steps.ToArray(), fords, bridges, stairs);
            (StartCenter, StartRadius, EndCenter, EndRadius) = (startCenter, startRadius, endCenter, endRadius);
            (StartPlaced, EndPlaced, StartReached, EndReached, Width) = (startPlaced, endPlaced, startReached, endReached, width);
            (World, Network, Planning, Ground, UnpricedLedge, Shaping) = (world, network, planning, ground, unpricedLedge, shaping);
            unchecked
            {
                int h = Road.Length * 31 + Steps.Length;
                foreach (Vector2 p in Road) h = (h * 31 + Bits(p.x)) * 31 + Bits(p.y);
                m_hash = (h * 31 + Network) * 31 + Bits(StartRadius) + Bits(EndRadius) * 7;
            }
        }

        /// <summary>The trial of <paramref name="road"/> as <see cref="PlanFromPath"/> makes it now.</summary>
        public static ApproachTrial Of(RoadPathfinder finder, List<Vector2> road, Vector2 startCenter, float startRadius,
            Vector2 endCenter, float endRadius, bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width) =>
            new(finder, road, finder.LastStairSteps, finder.Fords, finder.Bridges, finder.Stairs, startCenter, startRadius, endCenter, endRadius,
                startPlaced, endPlaced, startReached, endReached, width, GenerationWorld, IslandNetworkVersion, NetworkCutoff.PlanningStamp, RoadStairRuns.GroundGeneration,
                StairLayout.UnpricedLedge,
                (RoadSpatialGrid.SuppressWiggle ? 1 : 0) | (RoadSwitchbacks.SuppressFillets ? 2 : 0) | (RoadSwitchbacks.SuppressSwitchbacks ? 4 : 0)
                | (RoadSwitchbacks.SuppressBends ? 8 : 0) | (RoadSwitchbacks.LeastBends ? 16 : 0));

        private static int Bits(float v) => TerrainFingerprint.Bits(v);
        private static bool Same(float a, float b) => Bits(a) == Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);

        public bool Equals(ApproachTrial? o)
        {
            if (o is null) return false;
            if (ReferenceEquals(this, o)) return true;
            if (m_hash != o.m_hash || !ReferenceEquals(Finder, o.Finder) || !ReferenceEquals(World, o.World)) return false;
            if (Fords != o.Fords || Bridges != o.Bridges || Stairs != o.Stairs) return false;
            if (!Same(StartCenter, o.StartCenter) || !Same(StartRadius, o.StartRadius) || !Same(EndCenter, o.EndCenter) || !Same(EndRadius, o.EndRadius)) return false;
            if (StartPlaced != o.StartPlaced || EndPlaced != o.EndPlaced || StartReached != o.StartReached || EndReached != o.EndReached) return false;
            if (!Same(Width, o.Width) || Network != o.Network || !ReferenceEquals(Planning, o.Planning) || Ground != o.Ground || UnpricedLedge != o.UnpricedLedge || Shaping != o.Shaping) return false;
            if (Road.Length != o.Road.Length || Steps.Length != o.Steps.Length) return false;
            for (int i = 0; i < Road.Length; i++) if (!Same(Road[i], o.Road[i])) return false;
            for (int i = 0; i < Steps.Length; i++) if (!Same(Steps[i].from, o.Steps[i].from) || !Same(Steps[i].to, o.Steps[i].to)) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is ApproachTrial o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    /// <summary>
    /// The one pipeline from a searched (and snapped) path to a planned road: trim to the keep-out edges
    /// (<paramref name="startRadius"/>, <paramref name="endRadius"/> are those edges) and off wet ends, improve the
    /// approach to a location not placed first, drop the stubs where other network reaches the location
    /// (<paramref name="startReached"/>, <paramref name="endReached"/>: <see cref="EndReached"/>), detect and snap the
    /// crossings, lay the staircases, read the ground to meet at each end, refuse what preparation missed, plan; a road
    /// refused without its stubs is refused (<see cref="DropStubs"/>). Every road reaches it through <see cref="PlanSearchedPath"/>, which
    /// snaps the path and derives the edges first.
    /// </summary>
    internal static RoadPlan PlanFromPath(RoadPathfinder finder, List<Vector2> path, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width,
        RoadRules rules, float? startAskedRadius = null, float? endAskedRadius = null)
    {
        // The radius asked of each location (its keep-out edges are startRadius and endRadius): what its location ends are judged at.
        float startAsked = startAskedRadius ?? startRadius, endAsked = endAskedRadius ?? endRadius;
        List<Vector2>? trimmed = TrimWetEnds(TrimPathToRadii(path, startCenter, startRadius, endCenter, endRadius));
        if (trimmed == null || trimmed.Count < 2) return new RoadPlan { Path = path, Stop = PlanStop.NothingBetween };
        path = trimmed;
        // Whether the whole road with an approach a candidate proposes is built: planned by the one continuation
        // (PlanCandidate) and refused by none of the one list of refusals of a road as planned (RoadRefusal). A trial: no
        // grade statistic is kept (RoadGrade.Trial) and the planner's last refusal is left as it was; nothing is stored.
        // A trial the road being generated made already, exactly (ApproachTrial: everything the trial reads), is decided as
        // it was (OneRoad): nothing is stored while one road is planned. Not where this road found preparation missing
        // (LocationLevelling.PreparationMissedHere): a trial made then is refused for it, and one that finds it marks the road.
        bool Builds(List<Vector2> road)
        {
            Dictionary<ApproachTrial, bool>? made = t_trials;
            ApproachTrial? key = made != null && !LocationLevelling.PreparationMissedHere
                ? ApproachTrial.Of(finder, road, startCenter, startRadius, endCenter, endRadius, startPlaced, endPlaced, startReached, endReached, width)
                : null;
            if (key != null && made!.TryGetValue(key, out bool known))
            {
                System.Threading.Interlocked.Increment(ref m_trialsRepeated);
                return known;
            }
            string? why = RoadSpatialGrid.LastRefusal;
            Vector2? at = RoadSpatialGrid.RefusedAt;
            bool built;
            try
            {
                built = TrialBuilds(finder, road, startCenter, startRadius, endCenter, endRadius, startPlaced, endPlaced, startReached, endReached,
                    width, startAsked, endAsked, rules);
            }
            finally { RoadSpatialGrid.LastRefusal = why; RoadSpatialGrid.RefusedAt = at; }
            if (key != null && !LocationLevelling.PreparationMissedHere) made![key] = built;
            return built;
        }
        // A placed location's end is already on its landing's side, and is carried on onto the landing.
        var asSearched = path;
        if (!startPlaced) path = ImproveLocationApproach(path, startCenter, startRadius, width, true, rules, Builds);
        bool startKept = ReferenceEquals(path, asSearched);
        if (!endPlaced)
        {
            var before = path;
            path = ImproveLocationApproach(path, endCenter, endRadius, width, false, rules, Builds);
            // The start's candidates were judged with the end's old approach: with that improved, they are judged again.
            if (!startPlaced && startKept && !ReferenceEquals(path, before)) path = ImproveLocationApproach(path, startCenter, startRadius, width, true, rules, Builds);
        }
        return PlanCandidate(finder, path, startCenter, startRadius, endCenter, endRadius, startPlaced, endPlaced, startReached, endReached, width, rules);
    }

    /// <summary>
    /// Whether the whole road with an approach a candidate proposes (<paramref name="road"/>, PlanFromPath's trial) is built:
    /// planned by the one continuation (<see cref="PlanCandidate"/>), its location ends planned as generation plans them
    /// (<see cref="PlanLocationEnds"/>: the end it proposes an approach for, and the other unless it is a placed location's, whose
    /// way onto its landing the road itself plans), and refused by none of the one list (<see cref="RoadRefusal"/>, its location
    /// ends' refusals among them). <paramref name="startRadius"/>, <paramref name="endRadius"/>: the keep-out edges;
    /// <paramref name="startAsked"/>, <paramref name="endAsked"/>: the radii asked of the locations, which its location ends are
    /// judged at. A trial: no grade statistic kept (RoadGrade.Trial), nothing counted, said or stored.
    /// </summary>
    internal static bool TrialBuilds(RoadPathfinder finder, List<Vector2> road, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width,
        float startAsked, float endAsked, RoadRules rules) =>
        RoadGrade.Trial(() =>
        {
            List<RoadStairSpan>? laid = null;
            IReadOnlyCollection<Vector2>? laidAdded = null;
            Refusal? refusedFor = null;
            bool Builds(IReadOnlyCollection<Vector2>? stairsAddedAt)
            {
                RoadPlan trial = PlanCandidate(finder, road, startCenter, startRadius, endCenter, endRadius,
                    startPlaced, endPlaced, startReached, endReached, width, rules, stairsAddedAt);
                (laid, laidAdded) = (trial.Stairs, trial.StairsAddedAt);
                if (trial.Stop != PlanStop.Planned || trial.Plans == null) return false;
                var planned = new PlannedRoad
                {
                    StartCenter = startCenter, EndCenter = endCenter, Path = trial.Path, Plans = trial.Plans, Crossings = trial.Crossings, Stairs = trial.Stairs,
                    Ends = new LocationEndContext(startAsked, endAsked, trial.StartAtLocation, trial.EndAtLocation,
                        startAsked > 0f && PlacedLocations.TryGetReady(startCenter, out PlacedLocation s0) ? s0 : null,
                        endAsked > 0f && PlacedLocations.TryGetReady(endCenter, out PlacedLocation s1) ? s1 : null,
                        width, startRadius, endRadius),
                };
                PlanLocationEnds(planned, null, tally: false, landOnFlight: t_capture == null, rules);
                refusedFor = RoadRefusal(planned, out _, rules);
                return refusedFor == null;
            }
            // Refused with a foot kept on a raised landing: tried once more with its stair added, as generation builds it.
            bool builds = Builds(null);
            // Refused for a raised landing it names (refusedFor; a trial not planned at all is not one: its planning asked already).
            if (builds) return true;
            var (ran, again) = WithStairsAdded(laid, laidAdded, set => Builds(set), b => !b, StairsAddedAt.Trial, refusedFor);
            return ran && again;
        });

    /// <summary>
    /// The continuation of <see cref="PlanFromPath"/> once the approaches are chosen, for the road as it is planned and for
    /// each approach a candidate proposes (RoadLocationApproach.Improve's evaluator): drop the stubs where other network reaches
    /// the location, detect and snap the crossings, meet their ends, lay the staircases, read the ground to meet at each end,
    /// refuse what preparation missed, plan; a road refused without its stubs is refused (<see cref="DropStubs"/>). Never improves an
    /// approach itself. The one owner of an approach candidate's construction (docs/OWNERS.md).
    /// </summary>
    internal static RoadPlan PlanCandidate(RoadPathfinder finder, List<Vector2> path, Vector2 startCenter, float startRadius,
        Vector2 endCenter, float endRadius, bool startPlaced, bool endPlaced, bool startReached, bool endReached, float width,
        RoadRules rules, IReadOnlyCollection<Vector2>? stairsAddedAt = null, IReadOnlyList<(Vector2 site, FordStyle style)>? refusedTreatments = null)
    {
        var result = new RoadPlan { Path = path };
        // The search's own line while a shaped candidate is planned (PlanShapedOrPlain): its crossings' searched moves are read on it.
        List<Vector2>? searchedLine = null;
        var given = new List<Vector2>(path);
        // The feet laid with their stair added (WithStairsAdded); this road planned again so, from the same inputs.
        IReadOnlyCollection<Vector2>? added = stairsAddedAt;
        result.LayAgain = set => PlanCandidate(finder, new List<Vector2>(given), startCenter, startRadius, endCenter, endRadius,
            startPlaced, endPlaced, startReached, endReached, width, rules, set, refusedTreatments);
        result.TreatAgain = refused => PlanCandidate(finder, new List<Vector2>(given), startCenter, startRadius, endCenter, endRadius,
            startPlaced, endPlaced, startReached, endReached, width, rules, added, refused);
        Vector2 beforeStart = path[0], beforeEnd = path[path.Count - 1];
        var withStubs = path;
        path = DropStubs(path, rules, startReached, endReached) ?? path;
        // An end moved to a junction takes its height from the road it joins,
        // not from the location it no longer reaches: aiming at the location's edge
        // from the junction refused short roads as "ends too far apart for
        // the cap".
        bool startAtLocation = path[0] == beforeStart, endAtLocation = path[path.Count - 1] == beforeEnd;
        // A stub dropped at a Location already served (the island's start too, WayEnd) that joins a way in there straight away
        // (LocationWaysIn.OnAWayIn) is a second way in, never built. Where the whole road is a duplicate
        // (DuplicateWhole: its other end reached too; PlanStop.Duplicate), it is dropped (GenerateRoad). Else the road to it is still built, from the
        // junction: only the duplicate part is dropped.
        bool stubOnAWayIn = false;
        foreach (var (moved, centre, radius, at, atStart) in new[]
            { (!startAtLocation, startCenter, startRadius, path[0], true), (!endAtLocation, endCenter, endRadius, path[path.Count - 1], false) })
        {
            if (!moved || !WayEnd(centre, radius) || !LocationWaysIn.OnAWayIn(centre, at, rules)) continue;
            stubOnAWayIn = true;
            if (!DuplicateWhole(atStart, startReached, endReached)) continue;
            RoadSpatialGrid.LastRefusal = DuplicateRefusal;
            result.Path = path;
            result.Stop = PlanStop.Duplicate;
            result.DuplicateOf = (centre, at);
            return result;
        }
        // Detected, snapped to a crossing an earlier road made a few metres off (it takes that site's banks and ends, so this
        // road is painted up to the one bridge built there), each crossing's ends met (StructureEnds.MeetEnds, the road
        // brought to each end's foot), stairs laid, the ground to meet at each end read, and planned.
        // A bridge's end refused for a climb too steep for its rests is given up as any other unmet end (GenerateRoadCore's
        // ban and search again); it takes a pitch only if nothing else reaches its destination (RouteIsland's last round).
        // A Mistlands viaduct's end so refused, on a generated road (an island worker's: a manual road never plans as the
        // last resort), is planned once more as the last resort (RoadPitches.AsLastResort) through the same flow, every
        // re-plan of this candidate alike: the ban would drop the viaduct, and nothing but the pitch reaches its end once
        // every way of meeting it (MeetEnds, its stairs, its approaches) was refused for its rests. Judged and budgeted
        // as it is committed (RoadRefusal); not planned so, it is refused as the normal flow refused it, round the same end.
        // A road through standing water outside the Mistlands is also shaped (pulled and swayed, RoadSpatialGrid.PullAndSway) before its crossings are
        // found, on the stretches between the structures the search bought (each kept as it was: a stair step's or a viaduct's
        // jump one consecutive pair, a river crossing's points), so a pool's crossing is detected on the swayed line, whose wet
        // points have moved onto drier ground where the sway finds it. The shaped and the plain candidate are both planned, and
        // the shaped one is kept only as the sway's own rule keeps a swayed plan (it plans, and moves no more earth than the
        // plain one: RoadWiggle.NoMoreEarth); where neither plans, the plain one's refusal stands. A crossing's searched moves
        // are the search's own line's. The last resort for a viaduct's end (Plan) is asked of the two together, once neither planned
        // without it: a pitch is never taken by the shaped line where the plain one planned without one.
        bool Plan(List<Vector2> on, bool atStart, bool atEnd, IReadOnlyList<(Vector2 from, Vector2 to)>? steps = null)
        {
            int rests = RoadPitches.RestsRefusals;
            bool planned = PlanShapedOrPlain(on, atStart, atEnd, steps);
            if (planned && result.Plans == null && !RoadPitches.LastResort && RoadPitches.RestsRefusals > rests && CrossIslandReads.Me > 0
                && result.Unmet is RoadCrossing end && !end.Shared && IsViaduct(end, rules))
            {
                System.Threading.Interlocked.Increment(ref m_viaductEndsTriedAgain);
                string what = FormattableString.Invariant($"a viaduct's end, ({end.FromBank.x:F0}, {end.FromBank.y:F0}) -> ({end.ToBank.x:F0}, {end.ToBank.y:F0})");
                planned = RoadPitches.AsLastResort(what, () => PlanShapedOrPlain(on, atStart, atEnd, steps));
                if (planned && result.Plans != null) System.Threading.Interlocked.Increment(ref m_viaductEndsPlanned);
                else if (planned && result.Plans == null && result.Unmet == null) result.Unmet = end;
            }
            return planned;
        }
        bool shapedTried = false;
        bool tryingHump = false;
        bool PlanShapedOrPlain(List<Vector2> on, bool atStart, bool atEnd, IReadOnlyList<(Vector2 from, Vector2 to)>? steps)
        {
            shapedTried = false;
            if (ShapeBeforeCrossings(on, atStart, atEnd, steps) is not List<Vector2> shaped)
                return PlanTreatments(on, atStart, atEnd, steps);
            shapedTried = true;
            bool was = RoadSpatialGrid.ShapedBeforeCrossings;
            var searchedWas = searchedLine;
            bool shapedPlanned;
            RoadPlanState? shapedState = null;
            RoadSpatialGrid.ShapedBeforeCrossings = true;
            searchedLine = on;
            try
            {
                shapedPlanned = PlanTreatments(shaped, atStart, atEnd, steps);
                if (shapedPlanned && result.Plans != null) shapedState = RoadPlanState.Of(result);
            }
            finally { RoadSpatialGrid.ShapedBeforeCrossings = was; searchedLine = searchedWas; }
            bool plainPlanned = PlanTreatments(on, atStart, atEnd, steps);
            if (shapedState != null && (!plainPlanned || result.Plans == null
                || RoadWiggle.NoMoreEarth(shapedState.Plans!, result.Plans, GroundBeforeRoads(GenerationWorld!), rules)))
            {
                shapedState.Into(result);
                return true;
            }
            System.Threading.Interlocked.Increment(ref m_shapedFirstFellBack);
            return plainPlanned;
        }
        List<Vector2>? ShapeBeforeCrossings(List<Vector2> on, bool atStart, bool atEnd, IReadOnlyList<(Vector2 from, Vector2 to)>? steps)
        {
            if (!(rules.Sway > 0f) || RoadSpatialGrid.SuppressWiggle || RoadSpatialGrid.ShapedBeforeCrossings || GenerationWorld == null
                || on.Count < 3)
                return null;
            WorldGenerator world = GenerationWorld;
            // Shaping first is the swamp's: a road with any point where a biome says no (RoadRules.ShapedFirst: the Mistlands, any
            // point, RoadBiome.AnyIn) is planned on the search's own line alone. The
            // Mistlands' ground bends its roads on its own (the sway's biome factor there is none), and its valley roads are
            // planned once, not twice.
            if (RoadBiome.AnyIn(on, q => RoadBiome.At(world, q), b => !RoadRules.For(b).ShapedFirst)) return null;
            // Only a line that runs over standing water anywhere (the search's own probe, RoadCrossingDetector.SegmentCrossesRiver
            // on standing water) is detected in full: most roads have none, and are not detected twice.
            bool wet = false;
            for (int k = 1; k < on.Count && !wet; k++) wet = RoadCrossingDetector.SegmentCrossesRiver(on[k - 1], on[k], world, standing: true);
            if (!wet) return null;
            List<RoadCrossing> found = DetectCrossings(finder, on, rules);
            if (!found.Exists(c => c.Shallow)) return null;
            // Kept where they are, as spans of the path's own points: the stair steps and viaduct jumps the search bought (each a
            // consecutive pair of points), every point of a crossing that is not a pool's (a river's jump, a viaduct), and the held
            // structure ends. One pass over the path, its points looked up by where they stand.
            var keep = new bool[on.Count];
            var at = new Dictionary<(int, int), int>();
            for (int k = 0; k < on.Count; k++) at[(Mathf.RoundToInt(on[k].x), Mathf.RoundToInt(on[k].y))] = k;
            int Index(Vector2 p)
            {
                int bx = Mathf.RoundToInt(p.x), bz = Mathf.RoundToInt(p.y);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (at.TryGetValue((bx + dx, bz + dz), out int k) && (on[k] - p).sqrMagnitude < 1f) return k;
                return -1;
            }
            void KeepJump(Vector2 a, Vector2 b)
            {
                int ia = Index(a), ib = Index(b);
                if (ia >= 0) keep[ia] = true;
                if (ib >= 0) keep[ib] = true;
                if (ia >= 0 && ib >= 0) for (int k = Mathf.Min(ia, ib); k <= Mathf.Max(ia, ib); k++) keep[k] = true;
            }
            foreach (var (a, b) in steps ?? finder.LastStairSteps) KeepJump(a, b);
            foreach (var (a, b) in finder.LastViaductJumps) KeepJump(a, b);
            foreach (RoadCrossing c in found)
                if (!c.Shallow)
                    for (int k = Mathf.Max(0, c.FromIndex); k <= Mathf.Min(on.Count - 1, c.ToIndex); k++) keep[k] = true;
            if (RoadSpatialGrid.HeldPoints is List<Vector2> held) foreach (Vector2 h in held) { int k = Index(h); if (k >= 0) keep[k] = true; }
            keep[0] = keep[on.Count - 1] = true;
            bool reverseInside = atStart && t_reverseJoin is { IsLandingTier: true, Placed: not null };
            var arriving = reverseInside
                ? new RoadLocationProtection.Targets(startCenter, atEnd && endRadius > 0f ? endCenter : null, into: startCenter)
                : new RoadLocationProtection.Targets(atStart && startRadius > 0f ? startCenter : null, atEnd && endRadius > 0f ? endCenter : null);
            float Ground(Vector2 q) => reverseInside ? t_reverseJoin!.Placed!.Ground(q.x, q.y) : NaturalGround.ForSearch(q.x, q.y, world);
            // Each stretch between kept points shaped on its own, its two ends where they are: a kept span is copied as it is,
            // so a bought jump stays one consecutive pair (DvergrViaduct.AddJumps, the stair steps' match) and no point of a
            // river's crossing is swayed.
            var shaped = ShapedBetweenKept(on, keep, stretch => RoadSpatialGrid.PullAndSway(stretch, width, world, rules, Ground, null, arriving, sway: true));
            System.Threading.Interlocked.Increment(ref m_shapedFirst);
            return shaped;
        }
        bool PlanTreatments(List<Vector2> on, bool atStart, bool atEnd, IReadOnlyList<(Vector2 from, Vector2 to)>? steps)
        {
            // Each attempt starts with the searched path: the previous treatment's aprons and moved banks must not become the
            // next one's input (EachTreatment).
            var searched = new List<Vector2>(on);
            bool planned = false;
            EachTreatment((refused, failedCrossings) =>
            {
                planned = PlanTreatment(new List<Vector2>(searched), atStart, atEnd, steps, refused, failedCrossings);
                return planned && result.Plans == null;
            }, refusedTreatments);
            return planned;
        }
        // The pairs the last plan's ends were met as (StructureEnds.PairCombinations), and whether a pair's next combinations are
        // being tried (PlanTreatment).
        Dictionary<(Vector2 from, Vector2 to), int>? lastPairs = null;
        bool pairRetrying = false;
        bool PlanTreatment(List<Vector2> on, bool atStart, bool atEnd, IReadOnlyList<(Vector2 from, Vector2 to)>? steps,
            IReadOnlyList<(Vector2 site, FordStyle style)> refused, List<RoadCrossing> failedCrossings)
        {
            var treated = new List<Vector2>(on);
            result.Stop = PlanStop.Planned;
            result.Path = on;
            result.StartAtLocation = atStart; result.EndAtLocation = atEnd;
            result.Crossings = DetectCrossings(finder, on, rules, refused);
            SnapToExistingCrossings(result.Crossings, finder.Rules);
            foreach (RoadCrossing c in result.Crossings) c.Searched = searchedLine != null ? SearchedMovesOn(searchedLine, c) : SearchedMoves(on, c);
            if (refused.Count > 0 && result.Crossings.Exists(c => c.Shallow && c.Invalid))
            {
                result.Plans = null;
                // Keep the last failing crossing and its searched moves for route-around recovery.
                return true;
            }
            result.Unmet = null;
            // The fixed-point rule (StructureEnds.ToFixed): the road's own two ends, at the heights its planner holds them (ApproachGround, as below),
            // which an end within its landing reach of one is judged to (StructureEnds.ToFixed).
            // Read ahead of where the road reads them (below): a Location's preparation found missing here is the road's to find there, as
            // before (LocationLevelling.PreparationMissedHere is left as it was).
            bool missed = LocationLevelling.PreparationMissedHere;
            bool reverseInside = atStart && t_reverseJoin is { IsLandingTier: true, Placed: not null };
            var pinned = new StructureEnds.FixedEnds(on[0],
                reverseInside ? t_reverseJoin!.Placed!.Ground(on[0].x, on[0].y) : atStart ? ApproachGround(on[0], startCenter, startRadius) : null,
                on[on.Count - 1],
                atEnd ? ApproachGround(on[on.Count - 1], endCenter, endRadius) : null,
                reverseInside
                    ? new RoadLocationProtection.Targets(startCenter, atEnd && endRadius > 0f ? endCenter : null, into: startCenter)
                    : new RoadLocationProtection.Targets(atStart && startRadius > 0f ? startCenter : null, atEnd && endRadius > 0f ? endCenter : null));
            LocationLevelling.PreparationMissedHere = missed;
            if (MeetEnds(finder, on, result.Crossings, width, rules, pinned) is RoadCrossing unmet)
            {
                // No way of meeting one of its ends reaches the road: the road is searched round that crossing
                // (GenerateRoadCore), or refused.
                (result.Unmet, result.Plans) = (unmet, null);
                failedCrossings.Add(unmet);
                RoadSpatialGrid.LastRefusal = EndNotMet;
                return true;
            }
            // The pairs its crossings' ends were met as, and how many combinations each had (read now: later steps may meet ends
            // of their own).
            var pairs = StructureEnds.PairCombinations == null ? null : new Dictionary<(Vector2 from, Vector2 to), int>(StructureEnds.PairCombinations);
            lastPairs = pairs;
            result.Pairs = pairs;
            // The locations its ends still arrive at (a stub dropped onto a junction arrives at none): the only footprints whose
            // clearance a trimmed end may graze (RoadLocationProtection.Targets), its staircases' carried ends' roads too.
            var arriving = reverseInside
                ? new RoadLocationProtection.Targets(startCenter, atEnd && endRadius > 0f ? endCenter : null, into: startCenter)
                : new RoadLocationProtection.Targets(atStart && startRadius > 0f ? startCenter : null, atEnd && endRadius > 0f ? endCenter : null);
            int failedBefore = failedCrossings.Count;
            // Where the planner refuses the road at a crossing whose pairing the one-sided price
            // moved off each end's own cheapest way (StructureEnds.Pair; only there: a refused pool span keeps its own treatment
            // retry, EachTreatment), the road is planned again with that pair's next combination in price order, up to
            // MaxPairRetries combinations per road (skipped during cosmetic AcrossTheHumps trials).
            bool NextPairPlans(int failedBefore)
            {
                const int MaxPairRetries = 4;
                if (result.Plans != null || pairRetrying || tryingHump || pairs == null || failedCrossings.Count <= failedBefore) return false;
                var first = RoadPlanState.Of(result);
                var firstFailed = failedCrossings.GetRange(failedBefore, failedCrossings.Count - failedBefore);
                string? firstWhy = RoadSpatialGrid.LastRefusal;
                Vector2? firstAt = RoadSpatialGrid.RefusedAt;
                var ranks = new Dictionary<(Vector2 from, Vector2 to), int>();
                var named = firstFailed;
                var known = pairs;
                bool counted = false;
                int pairTries = 0;
                pairRetrying = true;
                try
                {
                    while (pairTries < MaxPairRetries)
                    {
                        // The first crossing the refusal names whose pair has a combination left.
                        (Vector2 from, Vector2 to)? next = null;
                        foreach (RoadCrossing c in named)
                        {
                            var key = StructureEnds.PairKey(c);
                            if (known != null && known.TryGetValue(key, out int n) && (ranks.TryGetValue(key, out int at) ? at : 0) + 1 < n) { next = key; break; }
                        }
                        if (next is not (Vector2, Vector2) k) break;
                        pairTries++;
                        ranks[k] = (ranks.TryGetValue(k, out int was) ? was : 0) + 1;
                        if (!counted) { System.Threading.Interlocked.Increment(ref StructureEnds.PairRetried); counted = true; }
                        System.Threading.Interlocked.Increment(ref StructureEnds.PairRetryPlans);
                        failedCrossings.RemoveRange(failedBefore, failedCrossings.Count - failedBefore);
                        var ranksWas = StructureEnds.PairRanks;
                        StructureEnds.PairRanks = new Dictionary<(Vector2 from, Vector2 to), int>(ranks);
                        bool again;
                        try { again = PlanTreatment(new List<Vector2>(treated), atStart, atEnd, steps, refused, failedCrossings); }
                        finally { StructureEnds.PairRanks = ranksWas; }
                        if (again && result.Plans != null)
                        {
                            System.Threading.Interlocked.Increment(ref StructureEnds.PairRetryPlanned);
                            return true;
                        }
                        named = failedCrossings.GetRange(failedBefore, failedCrossings.Count - failedBefore);
                        if (lastPairs != null) { known = known == null ? new() : new(known); foreach (var kv in lastPairs) known[kv.Key] = kv.Value; }
                    }
                }
                finally { pairRetrying = false; }
                failedCrossings.RemoveRange(failedBefore, failedCrossings.Count - failedBefore);
                failedCrossings.AddRange(firstFailed);
                first.Into(result);
                (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (firstWhy, firstAt);
                return false;
            }
            if (LandRefused())
            {
                // Refused as it is where its stretches of road are planned after its staircases: the same crossings named, and their
                // pairs' next combinations tried.
                (result.StairsRefused, result.Stairs, result.StairsAddedAt, result.Plans) = (null, new List<RoadStairSpan>(), added, null);
                if (NextPairPlans(failedBefore)) return true;
                result.Unmet = failedCrossings.FirstOrDefault();
                return true;
            }
            // Whether the road's stretches of road are refused before a staircase is laid, whatever staircases are laid: by the planner
            // that plans them after it, with each stretch to climb left open (OpenClimbs). A staircase is laid on its stretch started
            // lower or as the search put it, each on its own (RoadStairRuns.AsLaid), so the stretch of road up to one is refused only
            // where it is on both. The refusal is left as the planner leaves it.
            bool LandRefused()
            {
                var bought = steps ?? finder.LastStairSteps;
                if (bought.Count == 0 || GenerationWorld is not WorldGenerator world) return false;
                float Ground(Vector2 p) => RoadStairRuns.GroundAt(p.x, p.y, world);
                List<(int from, int to)> climbs = RoadStairRuns.Find(on, bought, Ground, result.Crossings);
                if (climbs.Count == 0) return false;
                int rests = RoadPitches.RestsRefusals;
                var (stub, why, at) = (LastStubBetween, RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
                float? fromGround = reverseInside ? t_reverseJoin!.Placed!.Ground(on[0].x, on[0].y) : atStart ? ApproachGround(on[0], startCenter, startRadius) : null;
                float? toGround = atEnd ? ApproachGround(on[on.Count - 1], endCenter, endRadius) : null;
                // A location's preparation found missing here is the road's to find where it reads its ends (below).
                LocationLevelling.PreparationMissedHere = missed;
                var kept = new OpenClimbs(RoadStairRuns.AsLaid(on, climbs, result.Crossings, Ground, rules, lower: false));
                var failed = new List<RoadCrossing>();
                bool Refused(OpenClimbs open) =>
                    PlanRoadPathWithCrossings(on, result.Crossings, width, finder.Rules, fromGround, toGround, null, arriving, failed, open) == null;
                RoadSpatialGrid.LastRefusal = null;
                RoadSpatialGrid.RefusedAt = null;
                if (Refused(kept) || kept.Refused.Count > 0
                    && Refused(new OpenClimbs(RoadStairRuns.AsLaid(on, climbs, result.Crossings, Ground, rules, lower: true), kept.Refused)))
                {
                    failedCrossings.AddRange(failed);
                    return true;
                }
                (LastStubBetween, RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (stub, why, at);
                RoadPitches.CountRestsRefusals(rests - RoadPitches.RestsRefusals);
                return false;
            }
            bool laidStairs = TryLayStairs(steps ?? finder.LastStairSteps, on, result.Crossings, arriving, added, out List<RoadStairSpan> stairs, rules, out RoadStairRuns.LayRefusal? stairsRefused);
            result.StairsRefused = laidStairs ? null : stairsRefused;
            if (!laidStairs)
            {
                result.Stop = PlanStop.Staircase;
                return false;
            }
            result.Stairs = stairs;
            result.StairsAddedAt = added;
            // The heights to meet are asked for at the road's OWN ends, after
            // trimming - not at the locations' centres. A road stops at the
            // exterior radius, which on a hillside is metres below the middle of
            // the location it is going to, and aiming at the middle builds that
            // difference as a rim around the doorstep.
            float? startGround = reverseInside ? t_reverseJoin!.Placed!.Ground(on[0].x, on[0].y) : atStart ? ApproachGround(on[0], startCenter, startRadius) : null;
            float? endGround = atEnd ? ApproachGround(on[on.Count - 1], endCenter, endRadius) : null;
            // Something this road needed was not prepared. Building it anyway
            // would put it through a footprint nothing could see, or land it on a
            // height nothing could read. Leaving the destination unconnected is
            // the recoverable half of that choice.
            if (LocationLevelling.PreparationMissedHere) { result.Stop = PlanStop.Preparation; return false; }
            RoadSpatialGrid.LastRefusal = null;
            result.Plans = PlanRoadPathWithCrossings(on, result.Crossings, width, finder.Rules, startGround, endGround, stairs,
                arriving, failedCrossings);
            if (reverseInside && result.Plans != null
                && ReversePlansOffShape(result.Plans, t_reverseJoin!.Placed!, t_reverseJoin.ChosenShape ?? t_reverseJoin.Placed!.Shape, width) != null)
            {
                if (RoadSpatialGrid.ShapedBeforeCrossings)
                {
                    result.Plans = null;
                }
                else if (!RoadSpatialGrid.SuppressWiggle)
                {
                    RoadSpatialGrid.SuppressWiggle = true;
                    try
                    {
                        var plain = PlanRoadPathWithCrossings(on, result.Crossings, width, finder.Rules, startGround, endGround, stairs,
                            arriving, failedCrossings);
                        if (plain != null) result.Plans = plain;
                    }
                    finally { RoadSpatialGrid.SuppressWiggle = false; }
                }
            }
            // A foot kept on the shorter flight whose raised landing the road cannot be planned with (its grade into the
            // foot, its held ends): planned once more with the stair added (WithStairsAdded), except inside PairRetry.
            if (result.Plans == null && !pairRetrying)
            {
                var (ran, planned) = WithStairsAdded(stairs, added, set =>
                {
                    failedCrossings.RemoveRange(failedBefore, failedCrossings.Count - failedBefore);
                    var was = added;
                    added = set;
                    try { return PlanTreatment(new List<Vector2>(treated), atStart, atEnd, steps, refused, failedCrossings); }
                    finally { added = was; }
                }, planned => planned && result.Plans == null, StairsAddedAt.Planning);
                if (ran) return planned;
            }
            if (NextPairPlans(failedBefore)) return true;
            if (result.Plans == null) result.Unmet = failedCrossings.FirstOrDefault();
            // A staircase across the road as planned at either end (RoadStairRuns.SpanAcrossItsRoad): its stretch closed to stairs
            // and the road searched again, as for one that could not be laid.
            if (result.Plans != null)
                foreach (RoadStairSpan stair in stairs)
                {
                    if (stair.Existing || RoadStairRuns.SpanAcrossItsRoad(stair, result.Plans, out string piece) is not string end) continue;
                    result.StairsRefused = RoadStairRuns.Refuse(stair, end, piece);
                    result.Plans = null;
                    result.Stop = PlanStop.Staircase;
                    return false;
                }
            return true;
        }
        // Over a hump the search climbed on stairs and came down again close by, the road straight across it on earthwork
        // first: both staircases dropped where that plans within the caps and meets the network as any road must.
        if (AcrossTheHumps(path, startAtLocation, endAtLocation)) return result;
        if (!Plan(path, startAtLocation, endAtLocation))
        {
            AcrossLoneShortFlights(startAtLocation, endAtLocation);
            return result;
        }
        // A dropped stub is cosmetic: a road refused without it is planned with it. One that joins a way into its Location
        // (stubOnAWayIn) is a duplicate of that way in: refused without it, the road is refused rather
        // than built with a stretch that only joins the same road straight away. One that
        // meets other road keeps the fallback: built with it, it is that Location's own far-side way in where it lays its own way
        // onto the landing; kept at a placed Location's ring it is a duplicate all the same (KeptAtItsRingBesideItsRoad, the one list).
        if (result.Plans == null && !ReferenceEquals(withStubs, path) && !stubOnAWayIn) Plan(withStubs, true, true);
        return result;

        // Each crest pair whose ends stand within RoadStairRuns.HumpReach (RoadStairRuns.Humps), last first: its stretch
        // laid as a straight road between its two ends, its stair steps dropped, and the road planned so. Kept where it
        // plans, its earthwork within the cap, no trench or ridge (RoadRidges) and no crossing, and it meets the network as any
        // road must (MeetingRefusal) near the stretch; a hump the caps, a trench or the network refuses stays stairs, and with no cap none is tried. True where the
        // road is planned so.
        bool AcrossTheHumps(List<Vector2> on, bool atStart, bool atEnd)
        {
            // Only within an earthwork cap: with none (0), nothing bounds the cut a hump's road would take.
            if (!rules.EarthworkCapped || finder.LastStairSteps.Count == 0 || GenerationWorld == null) return false;
            List<(int from, int to)> humps = RoadStairRuns.Humps(on, finder.LastStairSteps, GenerationWorld);
            if (humps.Count == 0) return false;
            IReadOnlyList<(Vector2 from, Vector2 to)> steps = finder.LastStairSteps;
            bool across = false;
            RoadPlanState? bestState = null;
            string? bestRefusal = null;
            Vector2? bestRefusedAt = null;
            for (int k = humps.Count - 1; k >= 0; k--)
            {
                var (from, to) = humps[k];
                Vector2 a = on[from], b = on[to];
                var straight = new List<Vector2>(on.GetRange(0, from + 1));
                int cells = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / RoadPathfinder.CellSize));
                for (int c = 1; c < cells; c++) straight.Add(Vector2.Lerp(a, b, c / (float)cells));
                straight.AddRange(on.GetRange(to, on.Count - to));
                var kept = RoadStairRuns.StepsOff(on, from, to, steps);
                bool humpPlanned;
                tryingHump = true;
                try { humpPlanned = Plan(straight, atStart, atEnd, kept); }
                finally { tryingHump = false; }
                if (!humpPlanned || result.Plans == null || !ClearOnEarthwork(new[] { (a, b, from, from + cells) }))
                {
                    if (!across && k > 0 && UnmetAfterHump(from + cells, on, humps, k)) break;
                    continue;
                }
                (on, steps, across) = (straight, kept, true);
                bestState = RoadPlanState.Of(result);
                (bestRefusal, bestRefusedAt) = (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
                System.Threading.Interlocked.Increment(ref m_humpsLevelled);
                if (RoadsLog) Log.LogDebug(FormattableString.Invariant($"[STAIRS] hump between ({a.x:F1}, {a.y:F1}) and ({b.x:F1}, {b.y:F1}): laid as road on earthwork, both staircases dropped"));
            }
            if (!across) return false;
            bestState!.Into(result);
            (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (bestRefusal, bestRefusedAt);
            return result.Plans != null;
        }

        bool UnmetAfterHump(int humpEnd, List<Vector2> onPath, List<(int from, int to)> allHumps, int kIndex)
        {
            if (shapedTried || result.Stop != PlanStop.Planned || result.Plans != null
                || result.Unmet is not RoadCrossing unmet || result.Crossings == null)
                return false;
            int prevTo = -1;
            for (int i = 0; i < result.Crossings.Count; i++)
            {
                RoadCrossing c = result.Crossings[i];
                if (ReferenceEquals(c, unmet)) continue;
                if (c.FromIndex < unmet.FromIndex && c.ToIndex > prevTo) prevTo = c.ToIndex;
            }
            bool isolated = prevTo > humpEnd
                || (unmet.FromIndex > humpEnd + 2
                    && StructureEnds.LastUnmetSaid is string said && said.StartsWith("the far end of", StringComparison.Ordinal)
                    && Vector2.Distance(unmet.FromBank, onPath[allHumps[kIndex].to]) > 24f);
            if (!isolated) return false;
            const float deckClearSq = 64f * 64f;
            for (int h = 0; h < kIndex; h++)
            {
                var (hf, ht) = allHumps[h];
                for (int p = hf; p <= ht; p++)
                {
                    Vector2 q = onPath[p];
                    if ((q - unmet.FromBank).sqrMagnitude < deckClearSq || (q - unmet.ToBank).sqrMagnitude < deckClearSq)
                        return false;
                }
            }
            return true;
        }

        // Whether the road as planned (result) is clear on and near each stair stretch it crosses on earthwork instead
        // (path[from..to], between a and b): no earthwork past the cap, no trench or ridge (RoadRidges) and no meeting with the
        // network refused (MeetingRefusal) within HumpCheckReach of it, and no crossing on it. The one judge of a stair stretch
        // laid as road (AcrossTheHumps, AcrossLoneShortFlights).
        bool ClearOnEarthwork(IReadOnlyList<(Vector2 a, Vector2 b, int from, int to)> across)
        {
            bool Near(Vector2 p)
            {
                foreach (var (a, b, _, _) in across)
                {
                    Vector2 ab = b - a;
                    float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                    if (Vector2.Distance(p, a + ab * t) <= HumpCheckReach) return true;
                }
                return false;
            }
            var past = new List<Vector2>();
            PastTerrainLimit(result.Plans!, rules.EarthworkLimit, past);
            return !(past.Exists(Near)
                || Ridges(result.Plans!, result.Crossings, rules, result.Stairs).Exists(st => st.Points.Exists(Near))
                || result.Crossings.Exists(c => across.Any(s => c.FromIndex <= s.to && c.ToIndex >= s.from))
                || MeetingRefusal(result.Plans!, out Vector2 meets, rules) != null && Near(meets));
        }

        // A short flight on its own in mid-road is not laid (RoadStairRuns.LoneShortFlight,
        // the stair layer's refusal of the lay). Its stretch is first laid as road on earthwork on the same line: its stair steps
        // dropped, the grade spread by the planner (RoadGrade) past the search's 8 m cell, and the road judged as a hump's is
        // (ClearOnEarthwork); a lay that then refuses another such flight drops that one too. Where that road does not plan or is
        // not clear, the lay's refusal stands as it was, and the road is searched again with that stretch closed to stairs
        // (GenerateRoadCore's WithoutThatStaircase: round the side hill, another way, or refused). Only within an earthwork cap,
        // as a hump's. True where the road is planned so.
        bool AcrossLoneShortFlights(bool atStart, bool atEnd)
        {
            if (!rules.EarthworkCapped || GenerationWorld == null || result.Stop != PlanStop.Staircase
                || result.StairsRefused?.Why != RoadStairRuns.Refusal.LoneShortFlight)
                return false;
            var refusal = RoadPlanState.Of(result);
            var (why, at) = (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
            IReadOnlyList<(Vector2 from, Vector2 to)> steps = finder.LastStairSteps;
            var across = new List<(Vector2 a, Vector2 b, int from, int to)>();
            while (result.Stop == PlanStop.Staircase && result.StairsRefused is { Why: RoadStairRuns.Refusal.LoneShortFlight } lone)
            {
                List<Vector2> on = result.Path;
                var (from, to) = lone.Stretch;
                if (from < 0 || to <= from || to >= on.Count) break;
                var kept = RoadStairRuns.StepsOff(on, from, to, steps);
                // None of the search's steps on it: nothing left to drop.
                if (kept.Count == steps.Count) break;
                across.Add((on[from], on[to], from, to));
                steps = kept;
                if (Plan(on, atStart, atEnd, steps) && (result.Plans == null || !ClearOnEarthwork(across))) break;
                if (result.Plans == null) continue;
                System.Threading.Interlocked.Increment(ref m_loneFlightsAsRoad);
                if (RoadsLog)
                    foreach (var (a, b, _, _) in across)
                        Log.LogDebug(FormattableString.Invariant($"[STAIRS] lone short flight between ({a.x:F1}, {a.y:F1}) and ({b.x:F1}, {b.y:F1}): laid as road on earthwork, its staircase dropped"));
                return true;
            }
            refusal.Into(result);
            (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (why, at);
            return false;
        }
    }

    /// <summary>How far from a hump's straight road its plan is read for earthwork past the cap and the network it meets
    /// (PlanFromPath): the stretch and the blend either side.</summary>
    private const float HumpCheckReach = 16f;

    private static int m_humpsLevelled;
    /// <summary>Roads planned with a lone short flight's stretch laid as road on earthwork this generation, built or not
    /// (PlanFromPath's AcrossLoneShortFlights).</summary>
    private static int m_loneFlightsAsRoad;
    private static int m_shapedFirst, m_shapedFirstFellBack;
    /// <summary>Searched roads through standing water shaped before their crossings were found this generation, and of them
    /// those planned crossings first because the shaped line did not plan (PlanCandidate).</summary>
    public static (int shaped, int fellBack) ShapedBeforeCrossings => (m_shapedFirst, m_shapedFirstFellBack);
    /// <summary>Crest pairs planned as road straight across their hump this generation, built or not (PlanFromPath).</summary>
    public static int HumpsLevelled => m_humpsLevelled;
    /// <summary>Roads planned with a lone short flight's stretch laid as road on earthwork this generation (<see cref="m_loneFlightsAsRoad"/>).</summary>
    public static int LoneFlightsAsRoad => m_loneFlightsAsRoad;

    internal static List<RoadSpatialGrid.PlannedPath>? PlanRoadPathWithCrossings(
        List<Vector2> path, List<RoadCrossing> crossings, float width, RoadRules rules, float? startGround, float? endGround,
        List<RoadStairSpan>? stairs = null, RoadLocationProtection.Targets locations = default,
        ICollection<RoadCrossing>? failedCrossings = null, OpenClimbs? climbs = null)
    {
        using var fitting = new RoadFittingActivity(IslandActivity);
        return PlanPieces(path, crossings, width, rules, startGround, endGround, stairs, locations, failedCrossings, climbs);
    }

    /// <summary>
    /// The one treatment loop for a road's water (a road's candidate, PlanCandidate, and a way onto a landing, PlanWayIn):
    /// <paramref name="attempt"/> detects, meets and plans with the shallow treatments refused so far, and says whether it failed in a
    /// way another treatment may mend (its failed crossings in the list it is given). A failed pool treatment is not a failed pool:
    /// each failed shallow ford's style is refused at its site and the detector asked for the next eligible one, up to
    /// <see cref="CrossingRetries"/> times, until an attempt plans, fails for another reason, or no new style is refused. The one
    /// owner of a shallow pool's treatment retry (docs/OWNERS.md). <paramref name="refusedFirst"/>: the styles refused at their sites
    /// before the first attempt (a road refused at its commit at a waded ford, <see cref="RoadPlan.TreatAgain"/>).
    /// </summary>
    internal static void EachTreatment(Func<IReadOnlyList<(Vector2 site, FordStyle style)>, List<RoadCrossing>, bool> attempt,
        IReadOnlyList<(Vector2 site, FordStyle style)>? refusedFirst = null)
    {
        var refused = refusedFirst != null ? new List<(Vector2 site, FordStyle style)>(refusedFirst) : new List<(Vector2 site, FordStyle style)>();
        var failedCrossings = new List<RoadCrossing>();
        for (int k = 0; ; k++)
        {
            failedCrossings.Clear();
            if (!attempt(refused, failedCrossings) || k >= CrossingRetries) return;
            int before = refused.Count;
            foreach (var c in failedCrossings)
            {
                if (!c.Shallow || c.Shared || c.Invalid || c.Kind != CrossingKind.Ford || c.ShallowSite is not Vector2 site) continue;
                var choice = (site, c.Style);
                if (!refused.Contains(choice)) refused.Add(choice);
            }
            if (refused.Count == before) return;
        }
    }

    /// <summary>The crossings of a finished path: its river crossings (RoadCrossingDetector) and
    /// the Mistlands viaducts its search bought over dry valleys (DvergrViaduct.AddJumps), in path
    /// order. With no search on this thread (<paramref name="finder"/> null), every river crossing and no viaduct.</summary>
    internal static List<RoadCrossing> DetectCrossings(RoadPathfinder? finder, List<Vector2> path,
        RoadRules runRules, IReadOnlyList<(Vector2 site, FordStyle style)>? refusedShallows = null)
    {
        bool bridges = finder?.Bridges ?? true, fords = finder?.Fords ?? true;
        bool viaducts = finder != null && finder.Viaducts && finder.Bridges;
        RoadRules rules = finder?.Rules ?? runRules; // the search passed, else the caller's record
        // A river viaduct the search bought spans its jump's segment, so the detector leaves
        // that segment to it (DvergrViaduct.IsRiverJump, judged as AddJumps judges it). The water
        // under it is the detector's own read (RoadCrossingDetector.LineOverWater), and its standing-water runs leave it too.
        Func<Vector2, Vector2, bool>? riverViaduct = viaducts && finder!.LastViaductJumps.Count > 0
            ? (a, b) => DvergrViaduct.IsRiverJump(a, b, finder.LastViaductJumps, GenerationWorld, runRules)
            : null;
        List<RoadCrossing> found = fords || bridges
            ? RoadCrossingDetector.Detect(path, GenerationWorld, rules, bridges, fords, refusedShallows, riverViaduct)
            : new List<RoadCrossing>();
        if (viaducts)
            DvergrViaduct.AddJumps(path, finder!.LastViaductJumps, GenerationWorld, found, runRules);
        return found;
    }

    /// <summary>
    /// Every crossing's ends met on <paramref name="path"/> (StructureEnds.MeetEnds, the one owner, every kind alike), the
    /// road brought to each end's foot; the first crossing with an end no way of meeting reaches, with the search's jump it
    /// lies on, or null. A stair step the search bought is never cut; each end's landing is within the earthwork cap across
    /// the road's <paramref name="width"/>.
    /// </summary>
    internal static RoadCrossing? MeetEnds(RoadPathfinder? finder, List<Vector2> path, List<RoadCrossing> crossings, float width,
        RoadRules rules, StructureEnds.FixedEnds? pinned = null)
    {
        IReadOnlyList<(Vector2 from, Vector2 to)> steps = finder?.LastStairSteps ?? (IReadOnlyList<(Vector2, Vector2)>)Array.Empty<(Vector2, Vector2)>();
        bool IsStep(Vector2 a, Vector2 b)
        {
            foreach (var (from, to) in steps)
                if ((Vector2.Distance(a, from) <= 1f && Vector2.Distance(b, to) <= 1f) || (Vector2.Distance(a, to) <= 1f && Vector2.Distance(b, from) <= 1f))
                    return true;
            return false;
        }
        // A valley viaduct's moved banks only where the search would have bought its line, on the ground its jump was bought on
        // (RoadPathfinder.MovedViaductAllowed, the search's own test of a viaduct's line), remembered with what that test reads.
        // The fixed-point rule: the points the road is pinned to, for the end rule (StructureEnds.RoadFixed).
        var wasPinned = StructureEnds.RoadFixed;
        StructureEnds.RoadFixed = pinned;
        StructureEnds.ForgetPlanWhy();
        RoadCrossing? unmet;
        try
        {
            unmet = StructureEnds.MeetEndsRemembered(path, crossings, GenerationWorld!, rules.EarthworkLimit, finder?.Rules ?? rules, steps, IsStep, width,
                finder != null ? finder.MovedViaductAllowed : null, finder?.MoveAsked());
        }
        finally { StructureEnds.RoadFixed = wasPinned; }
        // D11: every backstop use counted, a planned one (bought at its gates) a defect, classed.
        if (unmet != null) StructureEnds.Backstop(unmet, rules);
        return unmet;
    }

    /// <summary>The moves of the search's <paramref name="path"/> that <paramref name="c"/> lies on, from its
    /// <see cref="RoadCrossing.FromIndex"/> to its <see cref="RoadCrossing.ToIndex"/>: each step of a ford walked cell by
    /// cell, of a bank walked out to dry ground or moved back to a higher one, and the jump of a bridge or viaduct.</summary>
    /// <summary>A line shaped only on its stretches between kept points (<paramref name="keep"/>, its two ends always kept): each
    /// stretch of two moves or more handed to <paramref name="shape"/> with its two ends (which it keeps where they are), each run
    /// of kept points copied as it is, so a kept consecutive pair (a bought jump) stays one consecutive pair (PlanCandidate's
    /// shaped candidate).</summary>
    internal static List<Vector2> ShapedBetweenKept(List<Vector2> on, bool[] keep, Func<List<Vector2>, List<Vector2>> shape)
    {
        var shaped = new List<Vector2> { on[0] };
        int from = 0;
        for (int k = 1; k < on.Count; k++)
        {
            if (!keep[k] && k < on.Count - 1) continue;
            if (k - from >= 2)
            {
                var stretch = shape(on.GetRange(from, k - from + 1));
                for (int q = 1; q < stretch.Count - 1; q++) shaped.Add(stretch[q]);
            }
            shaped.Add(on[k]);
            from = k;
        }
        return shaped;
    }

    /// <summary>The moves of the search's own <paramref name="searched"/> line that a crossing found on a line shaped from it
    /// lies on (<see cref="SearchedMoves"/> for the line it was found on): every move within a cell (RoadPathfinder.CellSize, the
    /// bans' own reach) of the crossing's bank-to-bank line, else its banks.</summary>
    internal static List<(Vector2 from, Vector2 to)> SearchedMovesOn(List<Vector2> searched, RoadCrossing c)
    {
        var moves = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < searched.Count; i++)
            if (SegmentsWithin(searched[i - 1], searched[i], c.FromBank, c.ToBank, RoadPathfinder.CellSize)) moves.Add((searched[i - 1], searched[i]));
        if (moves.Count == 0) moves.Add((c.FromBank, c.ToBank));
        return moves;
    }

    private static bool SegmentsWithin(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float reach)
    {
        // Within reach where an end of one is near the other, or the two cross.
        if (Geometry2D.DistanceToSegment(a, c, d) <= reach || Geometry2D.DistanceToSegment(b, c, d) <= reach || Geometry2D.DistanceToSegment(c, a, b) <= reach || Geometry2D.DistanceToSegment(d, a, b) <= reach) return true;
        float d1 = Geometry2D.Cross(b - a, c - a), d2 = Geometry2D.Cross(b - a, d - a), d3 = Geometry2D.Cross(d - c, a - c), d4 = Geometry2D.Cross(d - c, b - c);
        return (d1 > 0f) != (d2 > 0f) && (d3 > 0f) != (d4 > 0f);
    }

    /// <summary>What a candidate's planning left in its <see cref="RoadPlan"/> (PlanCandidate's Plan, which plans a shaped
    /// and a plain candidate in turn and keeps one).</summary>
    private sealed class RoadPlanState
    {
        public PlanStop Stop;
        public List<Vector2> Path = null!;
        public List<RoadCrossing> Crossings = null!;
        public List<RoadStairSpan> Stairs = null!;
        public List<RoadSpatialGrid.PlannedPath>? Plans;
        public bool StartAtLocation, EndAtLocation;
        public RoadCrossing? Unmet;
        public IReadOnlyCollection<Vector2>? StairsAddedAt;
        public Dictionary<(Vector2 from, Vector2 to), int>? Pairs;
        public RoadStairRuns.LayRefusal? StairsRefused;
        public static RoadPlanState Of(RoadPlan r) => new()
        {
            Stop = r.Stop, Path = r.Path, Crossings = r.Crossings, Stairs = r.Stairs, Plans = r.Plans, StartAtLocation = r.StartAtLocation,
            EndAtLocation = r.EndAtLocation, Unmet = r.Unmet, StairsAddedAt = r.StairsAddedAt, Pairs = r.Pairs, StairsRefused = r.StairsRefused,
        };
        public void Into(RoadPlan r)
        {
            r.Stop = Stop; r.Path = Path; r.Crossings = Crossings; r.Stairs = Stairs; r.Plans = Plans; r.StartAtLocation = StartAtLocation;
            r.EndAtLocation = EndAtLocation; r.Unmet = Unmet; r.StairsAddedAt = StairsAddedAt; r.Pairs = Pairs; r.StairsRefused = StairsRefused;
        }
    }

    internal static List<(Vector2 from, Vector2 to)> SearchedMoves(List<Vector2> path, RoadCrossing c)
    {
        var moves = new List<(Vector2 from, Vector2 to)>();
        int from = Mathf.Clamp(c.FromIndex, 0, path.Count - 1), to = Mathf.Clamp(c.ToIndex, 0, path.Count - 1);
        for (int i = from; i < to; i++) moves.Add((path[i], path[i + 1]));
        if (moves.Count == 0) moves.Add((c.FromBank, c.ToBank));
        return moves;
    }

    /// <summary>
    /// A staircase joins the network: its earthwork goes in with the road's (at a location, only outside every footprint: the
    /// terrain writer leaves the location's own ground alone, and its clearance keeps the location's own rocks), its pieces are a
    /// structure source's, standing from now on for later roads. The one way a road's, an entry's and an approach's
    /// staircase is laid: its cuts, then the run.
    /// Generation lays the run its road's checks read (<see cref="WrittenRoad.RunOf"/>, made by <see cref="RunOf"/>). The one
    /// owner of joining a network (docs/OWNERS.md).
    /// </summary>
    private static void JoinNetwork(StairRun run, StairPlan plan, StairKit kit, bool atLocation, RoadRules rules)
    {
        RoadSpatialGrid.CommitCuts(CutsOf(plan, atLocation), StairLayout.CutWidth);
        foreach (RoadSpatialGrid.PlannedPath fill in FillsOf(plan))
            RoadSpatialGrid.CommitLevelled(fill.Points, fill.Heights, fill.Width, mound: true);
        AddToNetwork(run, plan, kit, rules);
    }

    /// <summary>A staircase's earthwork as it is laid (<see cref="JoinNetwork"/>, and a manual road's append): at a location, only
    /// outside every footprint.</summary>
    internal static IReadOnlyList<Vector3> CutsOf(StairPlan plan, bool atLocation) =>
        atLocation ? RoadStairRuns.CutsOutsideFootprints(plan) : plan.Cuts;

    /// <summary>A staircase's fills as it is laid (<see cref="JoinNetwork"/>, and a manual road's append): its top's walk-off corner
    /// fills (StairPlan.LipFills, RoadStairRuns.WalkOffFills), each a mound (StructureGround.Mound).</summary>
    internal static IEnumerable<RoadSpatialGrid.PlannedPath> FillsOf(StairPlan plan) =>
        plan.LipFills == null ? Enumerable.Empty<RoadSpatialGrid.PlannedPath>()
            : plan.LipFills.Select(f => new StructureGround.Mound(new List<Vector2> { new(f.x, f.z) }, f.y).Plan());

    /// <summary>
    /// Each flight off a deck <paramref name="crossings"/>' ends were met by (StructureEnds.Flight past the end stairs;
    /// a short end's way up or down, StructureEnds.ShortFlight) as the staircase
    /// it joins the network as, a generated road's (its write) and a manual road's (<see cref="AppendOf"/>) alike: from its foot,
    /// where the road meets it, to the deck's edge. A crossing shared with a road laid before keeps the ends, and the flights,
    /// that road met and laid. <paramref name="own"/>: the road's pieces as it stores them.
    /// </summary>
    internal static List<(RoadCrossing crossing, StructureEnds.End end, DeckFlight flight, StairRun run)> DeckFlightRuns(
        IEnumerable<RoadCrossing> crossings, IReadOnlyList<RoadSpatialGrid.PlannedPath> own)
    {
        var runs = new List<(RoadCrossing, StructureEnds.End, DeckFlight, StairRun)>();
        foreach (RoadCrossing c in crossings)
        {
            if (c.Shared) continue;
            foreach (StructureEnds.End? e in new[] { c.FromEnd, c.ToEnd })
                if (e is StructureEnds.End { Flight: DeckFlight flight } end)
                {
                    // From its foot to its top: down to the road, the road's end is its foot; up to it, the deck's edge is.
                    StairRun run = flight.Climbs ? RunOf(end.Edge, flight.Foot, flight.Plan, flight.Kit, atLocation: false)
                        : RunOf(flight.Foot, end.Edge, flight.Plan, flight.Kit, atLocation: false);
                    run.DeckTop = (end.Edge, end.Up, end.Height);
                    // Its road at its end on the road: this road's own piece that ends there, or under its end stair
                    // (StructureEnds.JoinOverlap): StairRun.FromRoad or ToRoad, what the end reader reads that end's road on,
                    // as RunOf finds a road's staircase's from the road's marks.
                    StairRoad? itsRoad = null;
                    foreach (RoadSpatialGrid.PlannedPath piece in own)
                        if (piece.Points.Count > 1 && itsRoad == null)
                        {
                            if (Vector2.Distance(piece.Points[0], flight.Foot) <= StructureEnds.JoinOverlap + RoadStairRuns.OnStep) itsRoad = StairRoad.Of(piece, atStart: true);
                            else if (Vector2.Distance(piece.Points[piece.Points.Count - 1], flight.Foot) <= StructureEnds.JoinOverlap + RoadStairRuns.OnStep) itsRoad = StairRoad.Of(piece, atStart: false);
                        }
                    if (flight.Climbs) run.ToRoad = itsRoad; else run.FromRoad = itsRoad;
                    runs.Add((c, end, flight, run));
                }
        }
        return runs;
    }

    /// <summary>A staircase's run as it is laid (<see cref="JoinNetwork"/>, and a manual road's append). <paramref name="roads"/>:
    /// the road's pieces as it stores them; the one planned to each end of <paramref name="span"/>
    /// (RoadSpatialGrid.PlannedPath.StairAtStart, StairAtEnd) is the road that meets it there (StairRun.FromRoad,
    /// StairRun.ToRoad), never a road found near it.</summary>
    internal static StairRun RunOf(Vector2 from, Vector2 to, StairPlan plan, StairKit kit, bool atLocation, Vector2? fromMeet = null,
        Vector2? toMeet = null, RoadStairSpan? span = null,
        IReadOnlyList<RoadSpatialGrid.PlannedPath>? roads = null)
    {
        var run = StairRun.FromPlan(from, to, RoadStairRuns.WidthOf(plan), plan, kit);
        run.KeepsLocationRocks = atLocation;
        run.FromMeet = fromMeet;
        // At a location, where its ground meets the foot finished onto it (StairPlan.LocationMeet): the location's end.
        // An approach climbing onto the landing (not reversed, its top the run's To): where its walker steps off its top onto the
        // location's ground (RoadStairRuns.TopOf: its finish's exit edge), where its plan's finish read its top
        // (RoadStairRuns.TopEnd). Recorded at its top stair's edge instead (the span's ToPoint, the plan's End, which a top's
        // finish leaves there), a 4 m top finished on two floors was read there a stair down laid past them (its top row's far
        // lane and the floor off the near one as far along the walk, as near the edge, float noise deciding): finished as
        // planned, unfinished as its road would be stored (EntryStairsEnds), and refused.
        run.ToMeet = toMeet ?? (atLocation ? plan.LocationMeet ?? (plan.Reversed ? null : RoadStairRuns.TopOf(plan)) : null);
        if (span?.DeckTop is { } deckTop) run.DeckTop = deckTop;
        if (span != null && roads != null)
            foreach (RoadSpatialGrid.PlannedPath piece in roads)
                foreach (var (mark, atStart) in new[] { (piece.StairAtStart, true), (piece.StairAtEnd, false) })
                    if (mark is { } m && ReferenceEquals(m.Stair, span))
                    {
                        if (m.AtTo) run.ToRoad = StairRoad.Of(piece, atStart); else run.FromRoad = StairRoad.Of(piece, atStart);
                    }
        return run;
    }

    /// <summary>A laid staircase's run becomes the network's: a structure source's pieces, standing from now on for later
    /// roads, its layout committed. <see cref="JoinNetwork"/>'s second half, and a manual road's, whose cuts go in its own
    /// append.</summary>
    private static void AddToNetwork(StairRun run, StairPlan plan, StairKit kit, RoadRules rules)
    {
        StairStructures.Add(run);
        StairStructures.MarkStanding(run, rules);
        RoadStairRuns.Laid(run, plan, kit);
        if (RoadsLog)
        {
            if (CountsShown) System.Threading.Interlocked.Increment(ref m_stairRuns);
            if (Tally is IslandTally laidBy) System.Threading.Interlocked.Increment(ref laidBy.StairRuns);
            t_stairRunsLaidHere++;
            // One line per end as laid, read on the ground its layout was decided on (StairEnds, the one end reader): an approach
            // stopped at its lip on its lip cuts on the ground they leave.
            Func<float, float, float> laidOn = RoadStairRuns.PlanningGround(run, GenerationWorld);
            if (plan.LipCuts != null) laidOn = RoadStairRuns.AfterWork(CutsOf(plan, atLocation: true), plan.LipFills, laidOn, new StairStructures.WalkFloor(new[] { run }));
            foreach (StairEnds.End end in StairEnds.Read(run, laidOn, rules, StairStructures.MetAtEnds(run)))
                Log.LogDebug(StairEnds.Line(end) + " (as laid)");
        }
    }

    /// <summary>Every staircase end of the network as generated, read on its finished ground (StairEnds.AuditAll): the counts,
    /// and a line for each end with no way off it or not verified. The one invariant every gate reads ("ends: N ok, M miss,
    /// K gap"; beside it "U not verified", a foot whose road is not known, StairEnds.OntoItsRoad); and
    /// beside it the network's twin ways into locations ("twins: N"). The tests and the offline tools read it; in the game nobody
    /// does and it would hold the frame for seconds, so there it is surveyed only with <see cref="RoadsLog"/> (road_stairs_ends
    /// reads the ends when asked).</summary>
    internal static void LogStairEnds(RoadRules rules)
    {
#if !ROADS_TESTS
        if (!RoadsLog) return;
#endif
        var world = GenerationWorld;
        var (lines, ok, miss, gap, unverified, unfinished) = StairEnds.AuditAll(run => StairEnds.GroundOf(world, rules), rules);
        Log.LogDebug($"  Staircase ends (StairEnds, on the finished ground): ends: {ok} ok, {miss} miss, {gap} gap, {unverified} not verified, {unfinished} unfinished; approaches laid with a bare top, no layout with a way off it: {RoadStairRuns.BareTopsKept}; merges' free layout not laid, both held ones out of budget: {RoadStairRuns.MergesFreeSkipped}");
        foreach (var (verdict, line) in lines)
            if (verdict != StairEnds.Verdict.Ok || line.Contains(" UNFINISHED: ")) Log.LogDebug("  " + line);
        // Beside it, the ways into locations (LocationWaysIn.Twins, the rule's own test over the whole network): no location has two
        // ways in arriving the same way ("twins: N", each named with its location and both ways' ends).
        var twins = LocationWaysIn.Twins();
        Log.LogDebug($"  Ways into locations (LocationWaysIn, the whole network): twins: {twins.Count}");
        foreach (var twin in twins) Log.LogDebug("  " + twin.line);
    }

    /// <summary>Whether a crossing is built as a Dvergr viaduct (BridgeStructures.IsViaduct, the one owner; the kind stored
    /// with it once the road is recorded).</summary>
    private static bool IsViaduct(RoadCrossing c, RoadRules rules) => BridgeStructures.IsViaduct(c, GenerationWorld, rules);

    /// <summary>A crossing with a structure at each end the road is held to (StructureEnds.Of): a viaduct, a bridge or a
    /// ford's spanned footbridge in any kit. The road ends on each end's foot at its height, come along its line or from its
    /// landing pad, as the one owner decided (StructureEnds.MeetEnds). A waded or raised ford is road.</summary>
    internal static bool MeetsTheRoad(RoadCrossing c, RoadRules rules) => BridgeStructures.Ends(c, GenerationWorld, rules).near.IsSet;

    /// <summary>
    /// The final check of a road's structures, on the road as BUILT: the road this road plans together
    /// with the network laid before it. Judging only the ends of this road's own planned pieces passed viaducts with road
    /// under their deck ends (another road, and the 3 m every bridge's road was painted in under its deck at the
    /// ground's height after the check), and a floor raised by a road's fill. The first
    /// crossing on the road that fails, with where and why, or null:
    /// <list type="bullet">
    /// <item>road under its deck (StructureEnds.UnderTheDeck), this road's or the network's;</item>
    /// <item>a valley viaduct under the floor over the finished ground (UnderTheFloor).</item>
    /// </list>
    /// Where what the road writes is known (<paramref name="written"/>, <see cref="Written"/>), the built road is read as it
    /// will stand once the road is stored (RoadTerrainModifier.AsStored: its own fill, pads and mounds, and the other roads it
    /// raises): the final check's and the crossing bans' alike, one reader (<see cref="WithNoKit"/>).
    /// </summary>
    internal static RoadCrossing? BuiltRefusal(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, out Vector2 where, out string why,
        RoadRules rules, ManualAppend? written = null)
    {
        // The first crossing on the road that fails, of every kind alike: each is searched round or refuses the road.
        why = "";
        where = default;
        using System.IDisposable? stored = CountedAsStored(written, crossings, ref s_builtReads, ref s_builtReadsAsStored);
        foreach (RoadCrossing c in crossings)
        {
            if (!MeetsTheRoad(c, rules) || c.Shared) continue;
            var (near, far) = BridgeStructures.Ends(c, GenerationWorld, rules);
            float deck = BridgeStructures.DeckHeight(c, GenerationWorld, rules), half = BridgeStructures.DeckHalfWidth(c, GenerationWorld, rules);
            // Road under the deck passes only where the one rule lets it (BridgeStructures.PassUnder), read once a point is under.
            BridgeStructures.UnderDeck? under = null;
            foreach (var (p, h, w) in StructureEnds.BuiltRoadNear(c.Center, c.Width * 0.5f + half + 4f, plans))
            {
                if (!StructureEnds.UnderTheDeck(p, h, w, near, far, deck, half)) continue;
                under ??= BridgeStructures.UnderDeckOf(c, GenerationWorld, rules);
                string? passWhy = null;
                if (under != null && BridgeStructures.PassUnder(p, h, w, under, out passWhy) != BridgeStructures.Under.Refused) continue;
                where = p; why = FormattableString.Invariant($"road under the deck at ({p.x:F1}, {p.y:F1}), {passWhy ?? $"{deck - h:F1} m below it"}");
                System.Threading.Interlocked.Increment(ref m_underDeckRefused);
                return c;
            }
        }
        if (UnderTheFloor(plans, crossings, rules) is RoadCrossing low) { where = low.Center; why = "a pier under the floor over the finished ground"; return low; }
        return null;
    }

    /// <summary>
    /// The first crossing of a road whose structure would stand on ground the network keeps out of, with where and why; null
    /// where none would. Each crossing with a deck that is its own (not one it shares with a road laid before it) is read by
    /// every piece it may be laid with (<see cref="BridgeStructures.EveryPieceItMayLay"/>) through the one ground owner
    /// (<see cref="NetworkGround.StructureRefusal"/>), the road's targets (its pieces' <see cref="RoadSpatialGrid.PlannedPath.Locations"/>)
    /// its own: a structure keeps out of every other location and every zone the network goes round as its road's line does,
    /// never laid on nor holding their ground (its railing, posts, piers and end steps reach past the road's width). Generation searches the road again without it
    /// (GenerateRoadCore's crossing bans) and refuses the road past them (<see cref="RoadRefusal"/>, which refuses every other road).
    /// Where what the road writes is known (<paramref name="written"/>, <see cref="Written"/>), each structure's pieces are
    /// solved on the ground as it will stand once the road is stored (RoadTerrainModifier.AsStored), as <see cref="WithNoKit"/>
    /// reads it: the final check's and the crossing bans' alike, one reader.
    /// </summary>
    internal static RoadCrossing? InAnotherLocation(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, out Vector2 at, out string why,
        RoadRules rules, ManualAppend? written = null)
    {
        at = default; why = "";
        WorldGenerator? world = GenerationWorld ?? WorldGenerator.instance;
        if (world == null) return null;
        using System.IDisposable? stored = CountedAsStored(written, crossings, ref s_inLocationReads, ref s_inLocationReadsAsStored);
        var own = plans.ConvertAll(p => p.Locations);
        Func<int, int, float>? finished = null;
        foreach (RoadCrossing c in crossings)
        {
            if (c.Shared || !BridgeStructures.HasDeck(c)) continue;
            var lays = new List<(BridgeStructures.Kit kit, bool weathered, List<StructurePiece> pieces)>(BridgeStructures.EveryLayItMay(c, world, rules));
            var pieces = new List<StructurePiece>();
            foreach (var lay in lays) pieces.AddRange(lay.pieces);
            if (NetworkGround.StructureRefusal(pieces, own, out at) is string refused)
            {
                why = $"{StructureInAnotherLocation}: {refused}";
                return c;
            }
            // Its railing's and parapet's pieces let clip a location or a kept zone, each lay's apart, for
            // the record to keep the one its kit and wear lay (WithNoKit reads its kit; NetworkGround.ClipsLaid).
            if (written != null)
            {
                var byLay = new List<NetworkGround.KitClips>(lays.Count);
                foreach (var lay in lays)
                {
                    var clips = new List<NetworkGround.Clip>();
                    NetworkGround.ClipsOf(lay.pieces, own, clips);
                    byLay.Add(new NetworkGround.KitClips(lay.kit, lay.weathered, clips));
                }
                written.CrossingClips[c] = byLay;
            }
            finished ??= StructureGround.Vertices(world, rules);
            if (StructureGround.FirstOnUnknownGround(pieces, finished) is StructurePiece unknown)
            {
                at = new Vector2(unknown.Position.x, unknown.Position.z);
                why = $"{StructureInAnotherLocation}: {StructureGround.NotKnown(unknown)}";
                return c;
            }
        }
        return null;
    }

    /// <summary>The refusal of a road whose crossing's structure would stand in another location (<see cref="InAnotherLocation"/>).</summary>
    internal const string StructureInAnotherLocation = "a bridge or span on ground the network keeps out of";

    /// <summary>
    /// The first crossing of a road with a deck that is its own (not one it shares with a road laid before it) and is built
    /// in no kit (<see cref="BridgeStructures.BuiltInNoKit"/>: the support rule breaks the bridge of every kit that fits it),
    /// with where and why; null where none is. A road is never stored over a deck with no structure: generation searches the
    /// road again without it (GenerateRoadCore's crossing bans, as a crossing in another location, <see cref="InAnotherLocation"/>)
    /// and refuses the road past them (<see cref="RoadRefusal"/>, which refuses every other road). Where what the road writes
    /// is known (<paramref name="written"/>, the one list's own assembly, <see cref="Written"/>), each deck is read on the
    /// ground as it will stand once the road is stored (RoadTerrainModifier.AsStored: its earthwork at the deck's ends in
    /// it), the ground its first build reads: the final check's (its <see cref="Written"/>) and the crossing bans' (the same
    /// assembly of the road as it stands when they ask, its location ends not laid yet) alike, one reader.
    /// </summary>
    internal static RoadCrossing? WithNoKit(List<RoadCrossing> crossings, out Vector2 at, out string why, RoadRules rules, ManualAppend? written = null)
    {
        at = default; why = "";
        WorldGenerator? world = GenerationWorld ?? WorldGenerator.instance;
        if (world == null || !HasOwnDeck(crossings)) return null;
        using System.IDisposable? stored = CountedAsStored(written, crossings, ref s_noKitReads, ref s_noKitReadsAsStored);
        foreach (RoadCrossing c in crossings)
        {
            if (c.Shared) continue;
            if (!BridgeStructures.BuiltInNoKit(c, world, rules, out BridgeStructures.Kit? kit))
            {
                // The clips of the lay its kit (read here) and wear build, kept with its road
                // (InAnotherLocation read every lay's).
                if (written != null && written.CrossingClips.TryGetValue(c, out List<NetworkGround.KitClips>? lays)
                    && NetworkGround.ClipsLaid(lays, kit, StructureWear.Enabled(rules)) is { Count: > 0 } laid)
                    written.Clipped.Add(new NetworkGround.Clipped(NetworkGround.ClipName(c), laid));
                continue;
            }
            at = c.Center;
            why = FormattableString.Invariant($"{DeckWithNoKit}: ({c.FromBank.x:F1}, {c.FromBank.y:F1}) -> ({c.ToBank.x:F1}, {c.ToBank.y:F1})");
            return c;
        }
        return null;
    }

    /// <summary>Whether a road has a crossing with a deck that is its own (not one it shares with a road laid before it): what
    /// <see cref="WithNoKit"/> reads, and nothing to read without one.</summary>
    private static bool HasOwnDeck(List<RoadCrossing> crossings) => crossings.Exists(c => !c.Shared && BridgeStructures.HasDeck(c));

    /// <summary>What a road writes as the crossing bans read it (GenerateRoadCore: <see cref="BuiltRefusal"/>,
    /// <see cref="InAnotherLocation"/>, <see cref="WithNoKit"/>): the one assembly (<see cref="Written"/>) of the road as it stands
    /// when they ask, its location ends not laid yet; counted.</summary>
    private static ManualAppend BanWritten(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs, RoadRules rules)
    {
        System.Threading.Interlocked.Increment(ref s_noKitBanWritten);
        return Written(plans, crossings, stairs, new(), new(), rules).Footprint;
    }

    /// <summary>The ground a crossing check reads, for a road with a deck of its own (<see cref="HasOwnDeck"/>, counted in
    /// <paramref name="asked"/>): with <paramref name="written"/>, as the road would be stored (RoadTerrainModifier.AsStored
    /// over its written points and the other roads it raises, counted in <paramref name="asStored"/>), until disposed; else
    /// the network as it stands (null).</summary>
    private static System.IDisposable? CountedAsStored(ManualAppend? written, List<RoadCrossing> crossings, ref int asked, ref int asStored)
    {
        if (!HasOwnDeck(crossings)) return null;
        System.Threading.Interlocked.Increment(ref asked);
        if (written == null) return null;
        System.Threading.Interlocked.Increment(ref asStored);
        return AsWritten(written);
    }

    /// <summary>The ground as the road <paramref name="written"/> would leave it once stored, until disposed
    /// (RoadTerrainModifier.AsStored): its points, the roads it raises in their order, its staircases' walks, and its landing's
    /// edits (the cuts it takes back, the staircase it cuts back). What every check of a road before it is stored reads.
    /// <paramref name="flights"/>: the flights off its decks it stores too (<see cref="DeckFlightRuns"/>, joined to the network with
    /// it as staircases: their cuts and walks), where the check reads them (the end check, <see cref="FinishedRefusal"/>).</summary>
    internal static System.IDisposable AsWritten(ManualAppend written, IReadOnlyList<(StairRun run, StairPlan plan)>? flights = null)
    {
        if (flights == null || flights.Count == 0)
            return RoadTerrainModifier.AsStored(WrittenPoints(written), written.Ground.Raises(), WrittenRuns(written), written.Landing);
        List<RoadSpatialGrid.RoadPoint> points = WrittenPoints(written);
        foreach (var (_, plan) in flights)
            foreach (Vector3 cut in plan.Cuts) points.Add(RoadSpatialGrid.CutPoint(cut, StairLayout.CutWidth));
        return RoadTerrainModifier.AsStored(points, written.Ground.Raises(), WrittenRuns(written).Concat(flights.Select(f => f.run)), written.Landing);
    }

    /// <summary>The staircases a road would store (<paramref name="written"/>, <see cref="Footprint"/>), whose walks floor its
    /// cuts once they are (StairStructures.CutFloor): what the ground as the road would be stored reads with its points.</summary>
    private static IEnumerable<StairRun> WrittenRuns(ManualAppend written) => written.Runs.Select(r => r.run);

    private static int s_noKitReads, s_noKitReadsAsStored, s_noKitBanWritten, s_builtReads, s_builtReadsAsStored, s_inLocationReads, s_inLocationReadsAsStored;
    /// <summary>Crossing verdict reads, including those on the road's written ground and the assemblies made by bans.
    /// Shared by the timing summary and the checks of those callers.</summary>
    internal readonly struct CrossingReadCounts
    {
        internal readonly (int asked, int asStored) NoKit, Built, InLocation;
        internal readonly int BanAssemblies;
        internal CrossingReadCounts((int, int) noKit, (int, int) built, (int, int) inLocation, int banAssemblies)
        { NoKit = noKit; Built = built; InLocation = inLocation; BanAssemblies = banAssemblies; }
        public override string ToString() =>
            $"no-kit verdicts asked {NoKit.asked} ({NoKit.asStored} on the road's written ground), built-road verdicts {Built.asked} ({Built.asStored}), another-location verdicts {InLocation.asked} ({InLocation.asStored}), {BanAssemblies} assemblies of what a road writes the crossing bans made";
    }

    internal static CrossingReadCounts CrossingReads => new(
        (s_noKitReads, s_noKitReadsAsStored), (s_builtReads, s_builtReadsAsStored), (s_inLocationReads, s_inLocationReadsAsStored), s_noKitBanWritten);

    /// <summary>The refusal of a road whose crossing's deck is built in no kit (<see cref="WithNoKit"/>).</summary>
    internal const string DeckWithNoKit = "a bridge or span no kit stands in (the support rule breaks every kit that fits)";

    /// <summary>The refusal of a road whose write would change the ground under a structure another road planned
    /// (<see cref="UnderAPlannedStructure"/>).</summary>
    internal const string GroundUnderAStructure = "it would change the ground under another road's bridge or staircase";

    /// <summary>The refusal of a road whose write would reach ground not known under a structure another road planned
    /// (<see cref="UnderAPlannedStructure"/>): a location's ground not read yet, which a road never writes (roads stop at the edge
    /// of locations not placed first), so said as an error.</summary>
    internal const string UnknownGroundUnderAStructure = "it would write ground not known under another road's bridge or staircase";

    /// <summary>
    /// Why a road may not be stored for the ground it would change under a structure another road planned, and where: the
    /// keep-clear of the ground under the network's structures (docs/OWNERS.md). A structure is planned and its kit saved when
    /// its road is stored, but laid only when its first zone is built; a later road that cut or filled under it meanwhile
    /// left it to be built on changed ground (refused at build, its road ending at a gap). So no later road changes a vertex
    /// one of them stands on (<see cref="PlannedGround"/>): every bridge, ford span and viaduct of the network in every kit it
    /// may be laid with, and every staircase. What the road writes is what it would store (<paramref name="written"/>, the
    /// one assembly of it, <see cref="Footprint"/>: its roads, junction fills, staircases' start pads, mounds and ways into its
    /// locations, its staircases' and crossings' cuts and the other roads it raises), read by the terrain writer's own verdict
    /// on those points alone (RoadTerrainModifier.Unwritten.Changes) over the ground as it stands. Not another road's: a crossing
    /// the road shares or rides (one of its <paramref name="crossings"/> on the same banks, RoadCrossing.SameBanks), a
    /// staircase it walks (an existing one of its <paramref name="stairs"/>) or lands on (<paramref name="landsOn"/>). Null where
    /// it changes none; else the vertex in <paramref name="at"/>. Generation searches a road again round it
    /// (<see cref="NearAPlannedStructure"/>, with the earthwork) and refuses what is left, as every other road is refused, by the
    /// one list (<see cref="RoadRefusal"/>).
    /// </summary>
    internal static string? UnderAPlannedStructure(ManualAppend written, IReadOnlyList<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs,
        out Vector2 at, RoadRules rules, StairRun? landsOn = null) => UnderAPlannedStructure(written, crossings, stairs, out at, out _, landsOn, null, rules);

    /// <summary><see cref="UnderAPlannedStructure(ManualAppend, IReadOnlyList{RoadCrossing}, IReadOnlyList{RoadStairSpan}, out Vector2, StairRun?)"/>,
    /// with why (<paramref name="reason"/>): <see cref="GroundUnderAStructure"/>, or where the road writes ground not known
    /// under one (a location's ground not read yet: RoadTerrainModifier.Unwritten.Verdict null)
    /// <see cref="UnknownGroundUnderAStructure"/>, refused as a road is refused for that structure, and said as an error
    /// naming the structure, the location and the road (<paramref name="road"/>): roads stop at the edge of locations not placed
    /// first, so it never writes there.</summary>
    internal static string? UnderAPlannedStructure(ManualAppend written, IReadOnlyList<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs,
        out Vector2 at, out string reason, StairRun? landsOn, string? road, RoadRules rules)
    {
        at = default;
        reason = GroundUnderAStructure;
        var unresolved = new List<(Vector2 vertex, string what)>();
        foreach (var (vertex, what) in ChangedUnderStructures(WrittenPoints(written), written.Ground.Raises(), crossings, stairs, landsOn, all: false,
                     rules, runs: WrittenRuns(written), unresolved: unresolved, landing: written.Landing))
        {
            at = vertex;
            if (what.StartsWith(LocationPieceMark, StringComparison.Ordinal))
            {
                reason = GroundUnderALocationsPieces;
                return FormattableString.Invariant($"{GroundUnderALocationsPieces}: {what.Substring(LocationPieceMark.Length)} at ({vertex.x:F0}, {vertex.y:F0})");
            }
            return $"{GroundUnderAStructure}: the {what}";
        }
        if (unresolved.Count == 0) return null;
        var (unknownAt, structure) = unresolved[0];
        at = unknownAt;
        reason = UnknownGroundUnderAStructure;
        string location = RoadLocationProtection.NearestFootprint(unknownAt, 0f, out RoadLocationProtection.Footprint f)
            ? FormattableString.Invariant($"({f.Centre.x:F1}, {f.Centre.y:F1})") : "(none found)";
        Log.LogError(FormattableString.Invariant(
            $"[KEEPCLEAR] road {road ?? "(unknown)"} would write ground not known at ({unknownAt.x:F0}, {unknownAt.y:F0}) under the {structure}, in the location at {location}, its ground not read: refused; a road stops at the edge of a location not placed first, so this should not happen"));
        return FormattableString.Invariant($"{UnknownGroundUnderAStructure}: the {structure}, in the location at {location}");
    }

    /// <summary>Points of <paramref name="plans"/> whose write would change the ground under a structure another road planned
    /// (<see cref="UnderAPlannedStructure"/>, over the road's own pieces alone, the staircase it would land on left out as
    /// the final check leaves it): the point nearest each such vertex goes in
    /// <paramref name="where"/>, once. What generation's re-routes round deep earthwork go round too, so a road the search led
    /// past a structure at its write's reach is searched again round it rather than refused by the final check.</summary>
    private static int NearAPlannedStructure(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs, List<Vector2>? where, RoadRules rules)
    {
        // Nothing to go round where no structure another road planned stands within the plans' write (the box
        // ChangedUnderStructures reads first), before the network's ride is read.
        WorldGenerator? world = GenerationWorld ?? WorldGenerator.instance;
        if (world == null) return 0;
        Vector2 low = new(float.PositiveInfinity, float.PositiveInfinity), high = new(float.NegativeInfinity, float.NegativeInfinity);
        foreach (RoadSpatialGrid.PlannedPath plan in plans)
            for (int i = 0; i < plan.Points.Count; i++)
            {
                float r = RoadSpatialGrid.ZoneReach(plan.WidthAt(i));
                Vector2 p = plan.Points[i];
                low = new Vector2(Mathf.Min(low.x, p.x - r), Mathf.Min(low.y, p.y - r));
                high = new Vector2(Mathf.Max(high.x, p.x + r), Mathf.Max(high.y, p.y + r));
            }
        bool any = false;
        foreach (var (ground, _) in PlannedStructures(world, crossings, stairs, null, low, high, rules))
            any |= ground.Low.x <= high.x && ground.High.x >= low.x && ground.Low.y <= high.y && ground.High.y >= low.y;
        if (!any) return 0;
        // The staircase it would land on, as its final check reads it (MeetingRefusal, as GenerateRoadCore lands a road on a
        // flight): that one is not another road's to keep clear of.
        MeetingRefusal(plans, out _, out RoadStairRuns.FlightLanding? landing, landOnFlight: t_capture == null, rules);
        // Its own pieces, as it would store them (OwnPieces, as Written reads them): a stretch riding a road already laid is
        // not stored, so it writes nothing.
        var points = new List<RoadSpatialGrid.RoadPoint>();
        foreach (RoadSpatialGrid.PlannedPath plan in OwnPieces(plans, StoredCrossings(crossings.ToList()), out _, out _, rules))
            points.AddRange(RoadSpatialGrid.PointsOf(plan, intoLocation: false));
        var nearest = new HashSet<Vector2>();
        foreach (var (vertex, _) in ChangedUnderStructures(points, new RoadSpatialGrid.Raises(new List<(RoadSpatialGrid.RoadPoint, float)>()), crossings, stairs, landing?.Run, all: true, rules))
        {
            Vector2 best = default;
            float bestSq = float.PositiveInfinity;
            foreach (RoadSpatialGrid.PlannedPath plan in plans)
                foreach (Vector2 p in plan.Points)
                    if ((p - vertex).sqrMagnitude < bestSq) { bestSq = (p - vertex).sqrMagnitude; best = p; }
            if (nearest.Add(best)) where?.Add(best);
        }
        return nearest.Count;
    }

    /// <summary>What a road would store as points (<paramref name="written"/>, <see cref="Footprint"/>), each as the terrain
    /// writer reads it once stored: its roads, fills, pads and mounds (RoadSpatialGrid.PointsOf), its ways into its locations as
    /// points into them, its staircases' and crossings' cuts at the widths they are committed at (RoadSpatialGrid.CutPoint,
    /// as <see cref="AppendManualRoad"/> and <see cref="CrossingGround.CommitGround"/> commit them). The other roads' points it
    /// raises are its CrossingGround.Raised.</summary>
    internal static List<RoadSpatialGrid.RoadPoint> WrittenPoints(ManualAppend written)
    {
        var points = new List<RoadSpatialGrid.RoadPoint>();
        foreach (RoadSpatialGrid.PlannedPath plan in written.WithFills) points.AddRange(RoadSpatialGrid.PointsOf(plan, intoLocation: false));
        foreach (RoadSpatialGrid.PlannedPath plan in written.IntoLocation) points.AddRange(RoadSpatialGrid.PointsOf(plan, intoLocation: true));
        foreach (Vector3 cut in written.StairCuts) points.Add(RoadSpatialGrid.CutPoint(cut, StairLayout.CutWidth));
        foreach (Vector3 cut in written.Ground.Cuts) points.Add(RoadSpatialGrid.CutPoint(cut, CrossingGround.CutWidth));
        return points;
    }

    /// <summary>
    /// The vertices of the ground the network's structures stand on (<see cref="PlannedGround"/>) that a road's write would
    /// change (RoadTerrainModifier.Unwritten.Changes: <paramref name="points"/> stored, and the stored points of
    /// <paramref name="raised"/> raised), each with what stands there, in the network's order: the
    /// structures another road planned (<see cref="UnderAPlannedStructure"/>), those the road shares, rides, walks or lands on
    /// left out. Only the first unless <paramref name="all"/>.
    /// </summary>
    private static IEnumerable<(Vector2 vertex, string what)> ChangedUnderStructures(List<RoadSpatialGrid.RoadPoint> points,
        RoadSpatialGrid.Raises raised, IReadOnlyList<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs,
        StairRun? landsOn, bool all, RoadRules rules, IEnumerable<StairRun>? runs = null, List<(Vector2 vertex, string what)>? unresolved = null,
        RoadStairRuns.FlightLanding? landing = null, bool piecesOnly = false)
    {
        WorldGenerator? world = GenerationWorld ?? WorldGenerator.instance;
        // How far each point may write: a road point as far as a zone gathers it (RoadSpatialGrid.ZoneReach, the writer's
        // widest reach), a cut its cut and batter (RoadTerrainModifier.CutReach). A box over them all, then per structure.
        float Reach(in RoadSpatialGrid.RoadPoint rp) => rp.cutOnly ? RoadTerrainModifier.CutReach(rp.w) : RoadSpatialGrid.ZoneReach(rp.w);
        // What its landing changes besides: the stored cuts it takes back (RoadStairRuns.CutsTakenBack), as far as their cut and
        // batter reach, and the walk floor under the pieces it takes away (StairLayout.PieceRun of each, as its take-back reads them).
        var landed = new List<(Vector2 p, float r)>();
        if (landing != null)
        {
            RoadSpatialGrid.CutsTakenBack back = RoadStairRuns.CutsTakenBack(landing);
            int me = CrossIslandReads.Me;
            foreach (Vector2 q in landing.Removed)
            {
                landed.Add((q, StairLayout.PieceRun));
                foreach (RoadSpatialGrid.RoadPoint rp in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(q.x, 0f, q.y), StairLayout.PieceRun))
                    if (back.Takes(rp, me)) landed.Add((rp.p, Reach(rp)));
            }
        }
        if (world == null || points.Count + raised.Count + landed.Count == 0) yield break;
        Vector2 low = new(float.PositiveInfinity, float.PositiveInfinity), high = new(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var (p, r) in points.Concat(raised.Sources).Select(rp => (rp.p, Reach(rp))).Concat(landed))
        {
            low = new Vector2(Mathf.Min(low.x, p.x - r), Mathf.Min(low.y, p.y - r));
            high = new Vector2(Mathf.Max(high.x, p.x + r), Mathf.Max(high.y, p.y + r));
        }
        var near = new List<(PlannedGround ground, string what)>();
        foreach (var (ground, what) in (piecesOnly ? Enumerable.Empty<(PlannedGround, string)>() : PlannedStructures(world, crossings, stairs, landsOn, low, high, rules)).Concat(LocationPieces(low, high)))
            if (ground.Low.x <= high.x && ground.High.x >= low.x && ground.Low.y <= high.y && ground.High.y >= low.y) near.Add((ground, what));
        if (near.Count == 0) yield break;
        // The points that may reach one of them, read by the writer as it would read them stored.
        var reaching = new List<RoadSpatialGrid.RoadPoint>();
        foreach (RoadSpatialGrid.RoadPoint rp in points)
        {
            float r = Reach(rp);
            if (near.Exists(n => n.ground.Low.x <= rp.p.x + r && n.ground.High.x >= rp.p.x - r && n.ground.Low.y <= rp.p.y + r && n.ground.High.y >= rp.p.y - r))
                reaching.Add(rp);
        }
        if (reaching.Count + raised.Count + landed.Count == 0) yield break;
        var unwritten = new RoadTerrainModifier.Unwritten(reaching, raised, world, runs, landing);
        Func<int, int, float> natural = (x, z) => NaturalGround.UnderTheWriter(x, z, world);
        foreach (var (ground, what) in near)
            foreach ((int x, int z) in ground.Vertices)
            {
                if (x < low.x || x > high.x || z < low.y || z > high.y) continue;
                float rise = unwritten.Rise(x, z, natural, out bool unknown, rules);
                if (unknown || !ground.Moved(rise)) continue;
                yield return (new Vector2(x, z), what);
                if (!all) yield break;
            }
        // Ground not known under a structure (a location's not read yet) is no verdict, never "no change": where the road
        // writes there, it is unresolved, and the road is refused for it (UnknownGroundUnderAStructure; the structure lays
        // nothing at its build, StructureGround.NotLaid).
        if (unresolved == null) yield break;
        foreach (var (ground, what) in near)
            foreach ((int x, int z) in ground.Unknown)
                if (x >= low.x && x <= high.x && z >= low.y && z <= high.y && unwritten.Verdict(x, z, natural, rules) == null)
                {
                    unresolved.Add((new Vector2(x, z), what));
                    break;
                }
    }

    /// <summary>
    /// The ground one structure of the network stands on: the whole-metre vertices its pieces' ground is saved from
    /// (StructureGround.Measure: within StructureGround.HeldReach across and StructureGround.HeldDepth of each piece but its
    /// debris and flair), on the finished ground as the network stood when it was first asked of (a road that could write
    /// there asks before it is stored, and a generated one that shares the crossing has it measured before: <see cref="SolveShared"/>; a
    /// manual road that shares it, and a road that walks or lands on a staircase, are not asked, so where one is stored before anything
    /// else asked, the ground is as that road left it), and the box round them. A bridge's over every piece it may be laid with
    /// (BridgeStructures.EveryPieceItMayLay: its kit is chosen only as it is first built), a staircase's over its pieces.
    /// Whether it is <see cref="Complete"/>: no vertex under its pieces not known (StructureGround.FirstOnUnknownGround, a
    /// location's ground not read yet, which Measure leaves out and under which a kit lays nothing).
    /// </summary>
    private sealed class PlannedGround
    {
        public readonly List<(int x, int z)> Vertices = new();
        /// <summary>The vertices under its pieces whose ground is not known (StructureGround.UnknownUnder): no verdict there
        /// (<see cref="ChangedUnderStructures"/>); the structure lays nothing at its build (StructureGround.NotLaid).</summary>
        public readonly List<(int x, int z)> Unknown = new();
        public Vector2 Low = new(float.PositiveInfinity, float.PositiveInfinity), High = new(float.NegativeInfinity, float.NegativeInfinity);
        /// <summary>Measured on ground all known: kept (<see cref="GroundOf"/>). One that is not leaves out what it could not
        /// read, so it is measured again until it is.</summary>
        public readonly bool Complete;
        /// <summary>Whether it is a placed Location's own built piece (<see cref="LocationPieces"/>): its ground may move a step
        /// either way (<see cref="Moved"/>).</summary>
        public readonly bool OfLocation;

        /// <summary>Whether a road that moves this ground by <paramref name="rise"/> (up positive, RoadTerrainModifier.Unwritten.Rise)
        /// changes it: a network structure's by any change the writer writes at all (RoadConstants.MinHeightDeltaThreshold); a
        /// Location's own built piece's by more than a walker's step either way (not StairLayout.Walkable from its ground to its
        /// moved ground, the one rule for every piece, on the ground or over it: a vanilla piece that breaks on a small change
        /// breaks unmodded too).</summary>
        public bool Moved(float rise) => OfLocation
            ? !StairLayout.Walkable(rise, 0f)
            : FloatBits.Abs(rise) > RoadConstants.MinHeightDeltaThreshold;

        /// <summary>A placed Location's built piece (<see cref="LocationPieces"/>): the vertices given, all known.</summary>
        public PlannedGround(List<(int x, int z)> vertices)
        {
            OfLocation = true;
            Complete = true;
            foreach (var (x, z) in vertices)
            {
                Vertices.Add((x, z));
                Low = new Vector2(Mathf.Min(Low.x, x), Mathf.Min(Low.y, z));
                High = new Vector2(Mathf.Max(High.x, x), Mathf.Max(High.y, z));
            }
        }

        public PlannedGround(IEnumerable<StructurePiece> pieces, WorldGenerator world, RoadRules rules)
        {
            var laid = new List<StructurePiece>(pieces);
            Func<int, int, float> finished = StructureGround.Vertices(world, rules);
            Complete = StructureGround.FirstOnUnknownGround(laid, finished) == null;
            void Bound(int x, int z)
            {
                Low = new Vector2(Mathf.Min(Low.x, x), Mathf.Min(Low.y, z));
                High = new Vector2(Mathf.Max(High.x, x), Mathf.Max(High.y, z));
            }
            foreach (GroundPin pin in StructureGround.Measure(laid, finished))
            {
                Vertices.Add((pin.X, pin.Z));
                Bound(pin.X, pin.Z);
            }
            if (Complete) return;
            var unknown = new HashSet<(int, int)>();
            foreach ((_, int x, int z) in StructureGround.UnknownUnder(laid, finished))
                if (unknown.Add((x, z))) { Unknown.Add((x, z)); Bound(x, z); }
        }
    }

    /// <summary>Each structure's ground (<see cref="PlannedGround"/>), measured once it is complete: by the crossing or staircase
    /// run itself, so the network as it now stands (a generation's, a loaded one's after a reload, a staircase cut back) is
    /// what is read, and a structure gone from it is forgotten with it.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, PlannedGround> s_plannedGround = new();

    /// <summary>A structure's ground (<see cref="PlannedGround"/>): the one kept for it, else measured now
    /// (<paramref name="measure"/>) and kept only where it is complete. One measured on ground not known (a location's not read
    /// yet) stays unresolved: it protects what it read, and is measured again at the next ask, until that ground is read.</summary>
    private static PlannedGround GroundOf(object structure, Func<PlannedGround> measure)
    {
        if (s_plannedGround.TryGetValue(structure, out PlannedGround? kept)) return kept;
        PlannedGround now = measure();
        return now.Complete ? s_plannedGround.GetValue(structure, _ => now) : now;
    }

    private static PlannedGround GroundUnder(RoadCrossing c, WorldGenerator world, RoadRules rules) =>
        GroundOf(c, () => new PlannedGround(BridgeStructures.EveryPieceItMayLay(c, world, rules), world, rules));

    /// <summary>A bridge or viaduct laid before that a generated road with <paramref name="crossings"/> shares or rides
    /// (RoadCrossing.SameBanks) is solved and its ground measured before that road writes anything:
    /// <see cref="UnderAPlannedStructure"/> lets such a road write at its banks, so what a later walk or road reads of it does not
    /// depend on which of them asked first. Kept in memory alone, not in a checkpoint: an island built on from one solves it again on
    /// the ground as it then is. A staircase walked or landed on is none of it.</summary>
    private static void SolveShared(IReadOnlyList<RoadCrossing> crossings, RoadRules rules)
    {
        if (crossings.Count == 0) return;
        foreach (RoadCrossing laid in LaidStructures())
        {
            bool shared = false;
            foreach (RoadCrossing c in crossings) shared |= RoadCrossing.SameBanks(laid, c);
            if (!shared) continue;
            StairKeepOut.OfStructure(laid, GenerationWorld, whole: true, rules);
            GroundUnder(laid, GenerationWorld, rules);
        }
    }

    /// <summary>The network's structures this thread sees (CrossingsSnapshot, StairStructures.Runs: on an island worker its own
    /// island's) with their ground, but those the road shares, rides, walks or lands on (<see cref="UnderAPlannedStructure"/>), and
    /// a crossing's only where it can stand within <paramref name="low"/>-<paramref name="high"/> (BridgeStructures.BoxOf): one that
    /// cannot is not solved.</summary>
    private static IEnumerable<(PlannedGround ground, string what)> PlannedStructures(WorldGenerator world, IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs, StairRun? landsOn, Vector2 low, Vector2 high, RoadRules rules)
    {
        foreach (RoadCrossing c in CrossingsSnapshot())
        {
            if (!BridgeStructures.HasDeck(c)) continue;
            bool own = false;
            foreach (RoadCrossing mine in crossings) own |= RoadCrossing.SameBanks(c, mine);
            if (own) continue;
            var (boxLow, boxHigh) = BridgeStructures.BoxOf(c);
            if (boxLow.x > high.x || boxHigh.x < low.x || boxLow.y > high.y || boxHigh.y < low.y) continue;
            PlannedGround ground = GroundUnder(c, world, rules);
            yield return (ground, FormattableString.Invariant($"{(IsViaduct(c, rules) ? "viaduct" : c.Kind == CrossingKind.Ford ? "ford span" : "bridge")} ({c.FromBank.x:F1}, {c.FromBank.y:F1}) -> ({c.ToBank.x:F1}, {c.ToBank.y:F1})"));
        }
        foreach (StairRun run in StairStructures.Runs)
        {
            if (ReferenceEquals(run, landsOn)) continue;
            StairPlan? laid = RoadStairRuns.LaidPlan(run);
            bool walked = false;
            foreach (RoadStairSpan st in stairs) walked |= st.Existing && laid != null && ReferenceEquals(st.Plan, laid);
            if (walked) continue;
            PlannedGround ground = GroundOf(run, () => new PlannedGround(run.Pieces, world, rules));
            yield return (ground, FormattableString.Invariant($"staircase ({run.From.x:F1}, {run.From.y:F1}) -> ({run.To.x:F1}, {run.To.y:F1})"));
        }
    }

    /// <summary>
    /// Why a way onto a placed Location's landing (<paramref name="entry"/>, a road into it, RoadLocationEntry) may not be built for
    /// the ground under the Location's own pieces: where its write, as the terrain writer will leave it (its earthwork and blend
    /// into the Location's ground), moves that ground by more than a step either way (<see cref="PlannedGround.Moved"/>). The one verdict the
    /// final check gives (<see cref="UnderAPlannedStructure"/>, <see cref="ChangedUnderStructures"/>), asked while the way is planned so
    /// a refused one gives way to the next (a staircase, the fallback landing). Null where it may.
    /// </summary>
    internal static string? UnderALocationsPieces(RoadSpatialGrid.PlannedPath entry, out Vector2 at, RoadRules rules)
    {
        at = default;
        List<RoadSpatialGrid.RoadPoint> points = RoadSpatialGrid.PointsOf(entry, intoLocation: true);
        foreach (var (vertex, what) in ChangedUnderStructures(points, new RoadSpatialGrid.Raises(new List<(RoadSpatialGrid.RoadPoint, float)>()),
                     Array.Empty<RoadCrossing>(), Array.Empty<RoadStairSpan>(), null, all: false, rules, piecesOnly: true))
        {
            at = vertex;
            return FormattableString.Invariant($"{GroundUnderALocationsPieces}: {what.Substring(LocationPieceMark.Length)} at ({vertex.x:F0}, {vertex.y:F0})");
        }
        return null;
    }

    /// <summary>What a Location's own built piece is called in a refusal (<see cref="UnderAPlannedStructure"/>), before its name.</summary>
    internal const string LocationPieceMark = "Location piece ";
    /// <summary>Why a road is refused where its write lowers, or raises past a step, the ground under a placed Location's own
    /// built pieces (<see cref="PlannedGround.Moved"/>, <see cref="LocationPieces"/>).</summary>
    internal const string GroundUnderALocationsPieces = "it would move the ground under a Location's own piece by more than a step";

    /// <summary>The placed Locations' own built pieces whose footprint lies within the box from <paramref name="low"/> to
    /// <paramref name="high"/>, each with the ground it stands on (<see cref="PieceVertices"/>): judged by the same writer's
    /// verdict as the network's structures (<see cref="ChangedUnderStructures"/>), moved a step either way at most
    /// (<see cref="PlannedGround.Moved"/>). Only a Location on the preload list, whose pieces were read where the game placed them.</summary>
    private static IEnumerable<(PlannedGround ground, string what)> LocationPieces(Vector2 low, Vector2 high)
    {
        if (float.IsInfinity(low.x) || float.IsInfinity(high.x)) yield break;
        Vector2 mid = (low + high) * 0.5f;
        foreach (RoadLocationProtection.Footprint f in RoadLocationProtection.FootprintsNear(mid, (high - low).magnitude * 0.5f))
        {
            if (!PlacedLocations.TryGetReady(f.Centre, out PlacedLocation location)) continue;
            foreach (var piece in s_locationPieces.GetValue(location, MeasurePieces)) yield return piece;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlacedLocation, List<(PlannedGround ground, string what)>> s_locationPieces = new();

    /// <summary>Whether the whole-metre vertex nearest <paramref name="p"/> is under one of
    /// <paramref name="location"/>'s own built pieces (<see cref="MeasurePieces"/>, <see cref="PieceVertices"/>: the ground the final
    /// check holds), or under one of the rocks and boulders it keeps (PlacedLocationShape.Body's
    /// boulders round its mouth and its kept Rocks, the rock owner's own choice, LocationRock.Kept; each by the same
    /// <see cref="PieceVertices"/>, by its real top where known), the ground the terrain writer then leaves to it
    /// (RoadLocationProtection.KeepsGround). A small rock an approach clears is not kept. Any thread.</summary>
    internal static bool UnderLocationBody(PlacedLocation location, Vector2 p) => !float.IsNegativeInfinity(BodyCutFloor(location, p));

    /// <summary>The lowest a cut may take the ground at the whole-metre vertex nearest <paramref name="p"/> under
    /// <paramref name="location"/>'s body (<see cref="UnderLocationBody"/>): never under one of its own built pieces (positive
    /// infinity: their ground is kept whole); down to the real top of the rocks it keeps there, never into it (a Location's
    /// rock holds the ground only down to its own real top: the highest top within
    /// <see cref="StructureGround.HeldReach"/>, <see cref="RockVertices"/>); anywhere off its body (negative infinity). What the
    /// terrain writer holds a cut at (RoadLocationProtection.CutFloor). Any thread.</summary>
    internal static float BodyCutFloor(PlacedLocation location, Vector2 p)
    {
        if (!s_pieceGround.TryGetValue(location, out var under))
            under = s_pieceGround.GetValue(location, s_buildPieceGround);
        long key = ((long)Mathf.RoundToInt(p.x) << 32) ^ (uint)Mathf.RoundToInt(p.y);
        return under.TryGetValue(key, out float floor) ? floor : float.NegativeInfinity;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlacedLocation, Dictionary<long, float>>.CreateValueCallback s_buildPieceGround = l =>
    {
        var under = new Dictionary<long, float>();
        foreach (var (ground, _) in s_locationPieces.GetValue(l, MeasurePieces))
            foreach (var v in ground.Vertices) under[((long)v.x << 32) ^ (uint)v.z] = float.PositiveInfinity;
        foreach (LocationRock rock in l.Shape.Body.Where(r => !r.Built).Concat(l.Shape.Rocks))
            foreach (var (x, z, top) in RockVertices(rock, l.Ground))
            {
                long key = ((long)x << 32) ^ (uint)z;
                if (!under.TryGetValue(key, out float was) || top > was) under[key] = top;
            }
        return under;
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlacedLocation, Dictionary<long, float>> s_pieceGround = new();

    /// <summary>Each of a placed Location's own built pieces (<see cref="LocationRock.Built"/>: walls, floors, stairs, railings; never its
    /// rocks or boulders, whose boxes from their colliders' corners overstate a rough rock by metres and refused end floors far from
    /// any rock face) with the ground under it, measured once on the ground the Location leaves (<see cref="PlacedLocation.Ground"/>).</summary>
    private static List<(PlannedGround ground, string what)> MeasurePieces(PlacedLocation location)
    {
        var pieces = new List<(PlannedGround, string)>();
        PlacedLocationShape shape = location.Shape;
        foreach (LocationRock rock in shape.Body.Where(r => r.Built))
        {
            List<(int x, int z)> under = PieceVertices(rock, location.Ground);
            if (under.Count == 0) continue;
            pieces.Add((new PlannedGround(under), FormattableString.Invariant(
                $"{LocationPieceMark}{location.Record.Prefab}'s {rock.Name} at ({rock.At.x:F1}, {rock.At.y:F1})")));
        }
        return pieces;
    }

    /// <summary>
    /// The whole-metre vertices under a Location's own built piece: within <see cref="StructureGround.HeldReach"/> across of its box
    /// (<see cref="LocationRock.Distance"/>), or of its real top where that is known (<see cref="LocationRock.Top"/>), where the ground
    /// the Location leaves (<paramref name="ground"/>) is known; at any height under it: the one rule (<see cref="PlannedGround.Moved"/>,
    /// a step either way) is the same for a piece on the ground and one over it.
    /// </summary>
    internal static List<(int x, int z)> PieceVertices(LocationRock rock, Func<float, float, float> ground) =>
        RockVertices(rock, ground).ConvertAll(v => (v.x, v.z));

    /// <summary><see cref="PieceVertices"/>, each vertex with the top of <paramref name="rock"/> that holds it, the height a cut over a
    /// kept rock is held at (<see cref="BodyCutFloor"/>): where the rock stands under the vertex, its real top there
    /// (<see cref="LocationRock.TopOver"/>: the dirt over it may be cut down to it, never into it); beside it, the highest of its real
    /// top's cells within <see cref="StructureGround.HeldReach"/> (the ground against its side is not cut away under its top); a rock
    /// whose real top is not known, its box's top (<see cref="LocationRock.MaxY"/>). In game a cave's mountain boulder 1-5 m under a
    /// crest held the crest whole a metre round every cell of it, and a staircase's top could not take 0.3 m off the crest.</summary>
    internal static List<(int x, int z, float top)> RockVertices(LocationRock rock, Func<float, float, float> ground)
    {
        var under = new List<(int x, int z, float top)>();
        float reach = StructureGround.HeldReach;
        Vector2 a = LocationRock.World(new Vector2(rock.HalfX, rock.HalfZ), rock.Yaw), b = LocationRock.World(new Vector2(rock.HalfX, -rock.HalfZ), rock.Yaw);
        float ex = Mathf.Max(FloatBits.Abs(a.x), FloatBits.Abs(b.x)) + reach, ez = Mathf.Max(FloatBits.Abs(a.y), FloatBits.Abs(b.y)) + reach;
        int topH = rock.Top == null ? 0 : rock.Top.Length / Math.Max(1, rock.TopW);
        // The highest cell of its real top within reach of the vertex; NaN where none is.
        float TopNear(int x, int z)
        {
            float highest = float.NaN;
            int r = Mathf.CeilToInt(reach);
            for (int k = z - r; k <= z + r; k++)
                for (int i = x - r; i <= x + r; i++)
                {
                    int ci = i - rock.TopX0, ck = k - rock.TopZ0;
                    if (ci < 0 || ck < 0 || ci >= rock.TopW || ck >= topH) continue;
                    float top = rock.Top![ck * rock.TopW + ci];
                    if (float.IsNaN(top) || Vector2.Distance(new Vector2(x, z), new Vector2(i, k)) - 0.5f > reach) continue;
                    if (!(top <= highest)) highest = top;
                }
            return highest;
        }
        for (int x = Mathf.FloorToInt(rock.At.x - ex); x <= Mathf.CeilToInt(rock.At.x + ex); x++)
            for (int z = Mathf.FloorToInt(rock.At.y - ez); z <= Mathf.CeilToInt(rock.At.y + ez); z++)
            {
                if (rock.Distance(new Vector2(x, z)) > reach) continue;
                float top = rock.MaxY;
                if (rock.Top != null)
                {
                    top = rock.TopOver(new Vector2(x, z));
                    if (float.IsNaN(top)) top = TopNear(x, z);
                }
                if (float.IsNaN(top)) continue;
                float h = ground(x, z);
                if (float.IsNaN(h)) continue;
                under.Add((x, z, top));
            }
        return under;
    }

    /// <summary>
    /// Whether a road, as planned, runs under the deck of a structure laid before it where it may not (BridgeStructures.PassUnder,
    /// the one rule: a player's headroom over the road clear of the deck's bodies, every kit with its supports), of every kind
    /// alike (a viaduct, a river bridge, a ford span): the other half of the built-result check (<see cref="BuiltRefusal"/>, which
    /// reads only the road's own crossings). The search asks the same rule of the cells under every laid deck
    /// (DvergrViaduct.MarkStanding) but for its two bank cells. The road is read every metre, as the build's own check reads it
    /// (StructureEnds.BuiltRoadNear).
    /// </summary>
    internal static string? UnderALaidDeck(List<RoadSpatialGrid.PlannedPath> plans, out Vector2 at)
    {
        at = default;
        List<LaidDeck> decks;
        lock (m_laidDecks) { if (m_laidDecks.Count == 0) return null; decks = new(m_laidDecks); }
        int me = CrossIslandReads.Me;
        foreach (var d in decks)
        {
            foreach (var (p, h, w) in PlanMetresNear(plans, d.Centre, d.Reach))
            {
                if (!StructureEnds.UnderTheDeck(p, h, w, d.Near, d.Far, d.Deck, d.Half)) continue;
                string? why = null;
                if (d.Under != null && BridgeStructures.PassUnder(p, h, w, d.Under, out why) != BridgeStructures.Under.Refused) continue;
                // Another island's structure is not this island's network (CrossIslandReads).
                if (!CrossIslandReads.Sees(me, d.Island))
                { CrossIslandReads.Skipped(d.Viaduct ? CrossIslandReads.Kind.Viaducts : CrossIslandReads.Kind.Crossings, d.Island, p); break; }
                at = p;
                System.Threading.Interlocked.Increment(ref m_underDeckRefused);
                string what = d.Viaduct ? "passes under a viaduct's deck" : d.Kind == CrossingKind.Ford ? "passes under a ford span's deck" : "passes under a bridge's deck";
                return what;
            }
        }
        return null;
    }

    /// <summary>A road's plans near <paramref name="at"/>, walked every metre: <see cref="StructureEnds.BuiltRoadNear"/>'s own walk of
    /// its plans, without the network's stored road.</summary>
    private static IEnumerable<(Vector2 p, float h, float w)> PlanMetresNear(List<RoadSpatialGrid.PlannedPath> plans, Vector2 at, float reach) =>
        StructureEnds.PlansNear(at, reach, plans);

    /// <summary>
    /// What later roads keep clear of, for each structure in the network (a shared one is the other road's): every deck that
    /// meets the road (<see cref="MeetsTheRoad"/>: a viaduct, a bridge or a ford's span in any kit), read by its own kit's
    /// ends, height and half width as <see cref="BuiltRefusal"/> reads it (<see cref="UnderALaidDeck"/>); and for a viaduct its
    /// ends and clearance (DvergrViaduct.MarkLaid) and, for a valley's, the cells under it (DvergrViaduct.MarkStanding). A generated road and a manual one as each is laid, and a saved network's crossings as it
    /// loads (<see cref="TryLoadGlobalRoadData"/>), alike: a reload keeps every road out of where the session that laid them
    /// kept it.
    /// </summary>
    private static void KeepClearOfViaducts(IEnumerable<RoadCrossing> crossings, RoadRules rules)
    {
        foreach (bool _ in KeepClearOfViaductsSteps(crossings, rules)) { }
    }

    /// <summary><see cref="KeepClearOfViaducts"/> as a preparation's steps, one structure a step: each deck's own solve is
    /// read (BridgeStructures.UnderDeckOf), the slow part of it; with <paramref name="sideBySide"/>, all of them first, on several
    /// threads (RoadParallel.SideWork), as its steps.</summary>
    private static IEnumerable<bool> KeepClearOfViaductsSteps(IEnumerable<RoadCrossing> crossings, RoadRules rules, RoadPreparation? sideBySide = null)
    {
        var unders = new Dictionary<RoadCrossing, BridgeStructures.UnderDeck?>();
        if (sideBySide != null)
        {
            List<RoadCrossing> decks = crossings.Where(c => !c.Shared && (IsViaduct(c, rules) || MeetsTheRoad(c, rules))).ToList();
            var read = new RoadParallel.SideWork<RoadCrossing, BridgeStructures.UnderDeck?>(decks, c => BridgeStructures.UnderDeckOf(c, GenerationWorld, rules));
            foreach (var step in RoadPreparation.Own(RoadParallel.Steps(read, sideBySide, "Setting up bridges", "bridges"))) yield return step;
            for (int i = 0; i < decks.Count; i++) unders[decks[i]] = read.Results[i];
        }
        foreach (var c in crossings)
        {
            if (c.Shared) continue;
            bool viaduct = IsViaduct(c, rules);
            int tag = DvergrViaduct.KeepClearTag(c);
            if (viaduct) DvergrViaduct.MarkLaid(c);
            else if (!MeetsTheRoad(c, rules)) continue;
            var (near, far) = BridgeStructures.Ends(c, GenerationWorld, rules);
            float half = BridgeStructures.DeckHalfWidth(c, GenerationWorld, rules);
            if (!unders.TryGetValue(c, out BridgeStructures.UnderDeck? under)) under = unders[c] = BridgeStructures.UnderDeckOf(c, GenerationWorld, rules);
            lock (m_laidDecks) m_laidDecks.Add(new LaidDeck(near, far, BridgeStructures.DeckHeight(c, GenerationWorld, rules), half, c.Center,
                c.Width * 0.5f + half + 4f, tag, viaduct, c.Kind, c, under));
            StairKeepOut.PartsChanged(tag);
            IslandNetworkChanged();
            yield return true;
        }
        // The cells under every deck (the search asks the one rule there, BridgeStructures.PassUnder, of every kit).
        foreach (var c in crossings)
        {
            if (c.Shared) continue;
            unders.TryGetValue(c, out BridgeStructures.UnderDeck? under);
            if (c.ValleyJump || under != null) DvergrViaduct.MarkStanding(c, under);
        }
    }

    /// <summary>A road's viaducts as it is laid: kept clear of (<see cref="KeepClearOfViaducts"/>), and its valley viaducts
    /// counted and said.</summary>
    private static void LayViaducts(List<RoadCrossing> crossings, string? label, RoadRules rules)
    {
        KeepClearOfViaducts(crossings, rules);
        foreach (var c in crossings)
        {
            if (!c.ValleyJump || c.Shared) continue;
            if (CountsShown) System.Threading.Interlocked.Increment(ref m_viaductsLaid);
            if (Tally is IslandTally laidBy) System.Threading.Interlocked.Increment(ref laidBy.ViaductsLaid);
            if (RoadsLog) Log.LogInfo($"[VIADUCT] road {label ?? "(unlabelled)"}: {DvergrViaduct.Describe(c, GenerationWorld, rules)}");
        }
    }


    /// <summary>
    /// The roads under decks in the network as generated (log only): for each laid deck (every kit), the stored road points
    /// under it (StructureEnds.BuiltRoadNear) the one rule lets pass (BridgeStructures.PassUnder), with the deck's height over the road; one line a deck with road under it, and the totals by
    /// kit, beside the road points the build refused under a deck (BuiltRefusal, UnderALaidDeck).
    /// </summary>
    private static void LogUnderpasses()
    {
        List<LaidDeck> decks;
        lock (m_laidDecks) decks = new(m_laidDecks);
        int viaducts = 0, stones = 0, woods = 0;
        foreach (LaidDeck d in decks)
        {
            if (d.Under == null) continue;
            int points = 0;
            float least = float.PositiveInfinity, most = float.NegativeInfinity;
            foreach (var (p, h, w) in StructureEnds.BuiltRoadNear(d.Centre, d.Reach, null))
            {
                if (BridgeStructures.PassUnder(p, h, w, d.Under, out _) != BridgeStructures.Under.Under) continue;
                points++;
                least = Mathf.Min(least, d.Deck - h);
                most = Mathf.Max(most, d.Deck - h);
            }
            if (points == 0) continue;
            if (d.Under.Kit == BridgeStructures.Kit.DvergrViaduct) viaducts++; else if (d.Under.Kit == BridgeStructures.Kit.Stone) stones++; else woods++;
            RoadCrossing c = d.Crossing;
            Log.LogInfo(FormattableString.Invariant(
                $"[UNDERPASS] {d.Under.Kit} deck ({c.FromBank.x:F1}, {c.FromBank.y:F1}) -> ({c.ToBank.x:F1}, {c.ToBank.y:F1}), deck {d.Deck:F2}: {points} road point(s) under it, deck {least:F1}-{most:F1} m over the road"));
        }
        Log.LogInfo($"[UNDERPASS] decks with road under them: viaducts {viaducts}, stone bridges {stones}, wooden kits {woods}; road points refused under a deck at the build {m_underDeckRefused}");
    }
    /// <summary>Nothing kept clear of: no viaduct's ends, deck or cells (<see cref="KeepClearOfViaducts"/>), for a new
    /// network and before a saved one's are put back.</summary>
    private static void ForgetViaducts()
    {
        DvergrViaduct.ResetStanding();
        lock (m_laidDecks) m_laidDecks.Clear();
        StairKeepOut.PartsChanged(0);
    }

    /// <summary>A deck in the network, of any kind, as <see cref="UnderALaidDeck"/> reads it: its ends, height and half width
    /// in its own kit, where to look for road under it, the island that laid it, and what it is (for the refusal's words).</summary>
    private readonly record struct LaidDeck(StructureEnds.End Near, StructureEnds.End Far, float Deck, float Half, Vector2 Centre, float Reach,
        int Island, bool Viaduct, CrossingKind Kind, RoadCrossing Crossing, BridgeStructures.UnderDeck? Under);

    /// <summary>The structures laid in the network so far (<see cref="KeepClearOfViaducts"/>: every deck that meets its road, a
    /// viaduct, a bridge or a ford's span), those this thread's island sees (CrossIslandReads), in the order laid:
    /// what a flight off a deck keeps its walk out of besides its own (StairKeepOut.ForFlight).</summary>
    internal static List<RoadCrossing> LaidStructures()
    {
        var laid = new List<RoadCrossing>();
        int me = CrossIslandReads.Me;
        lock (m_laidDecks)
            foreach (LaidDeck d in m_laidDecks)
                if (CrossIslandReads.Sees(me, d.Island)) laid.Add(d.Crossing);
        return laid;
    }

#if ROADS_TESTS
    /// <summary>Each laid deck as a walk under it reads it, in the order laid: measured again, it is another object.</summary>
    internal static BridgeStructures.UnderDeck?[] LaidUndersForTests() { lock (m_laidDecks) return m_laidDecks.ConvertAll(d => d.Under).ToArray(); }
#endif

    /// <summary>The decks in the network, every kind, for <see cref="UnderALaidDeck"/>.</summary>
    private static readonly List<LaidDeck> m_laidDecks = new();

    /// <summary>A valley viaduct on the road whose tallest pier over the finished ground (the road built under it, this
    /// road's plans and the network so far) is under the floor (DvergrViaduct.MinViaductPier), or null.</summary>
    internal static RoadCrossing? UnderTheFloor(List<RoadSpatialGrid.PlannedPath> plans, List<RoadCrossing> crossings, RoadRules rules)
    {
        foreach (RoadCrossing c in crossings)
        {
            if (!c.ValleyJump || c.Shared || !IsViaduct(c, rules)) continue;
            if (DvergrViaduct.TallestPierOnFinishedGround(c, GenerationWorld, plans, rules) < DvergrViaduct.MinViaductPier - 1e-3f) return c;
        }
        return null;
    }

    private static int m_inLocationSearchedRound, m_inLocationRefused, m_noKitSearchedRound, m_noKitRefused, m_builtSearchedRound, m_builtRefused;
    /// <summary>Bridges and spans (no valley viaduct) the built road did not allow, searched again without, and roads refused
    /// with a crossing of any kind the built road does not allow past those searches (<see cref="BuiltRefusal"/>).</summary>
    public static (int searchedRound, int refused) CrossingsTheBuiltRoadRefused => (m_builtSearchedRound, m_builtRefused);
    /// <summary>Roads first planned changing the ground under a structure another road planned (<see cref="NearAPlannedStructure"/>,
    /// counted with the roads log), and roads refused for it as finished (<see cref="UnderAPlannedStructure"/>).</summary>
    private static int m_keptClearSearched, m_keptClearRefused, m_unknownGroundRefused;
    private static int m_viaductsRefusedAtEnds, m_crossingsUnmetSearchedRound, m_bridgeEndsUnmet, m_endEarthworks, m_endPads, m_endShared, m_endStands, m_endSteps, m_endFlat, m_endOneStep, m_endMoreSteps, m_endUp,
        m_pairsStepped, m_pairsFlush, m_pairsOneSided;
    /// <summary>Road searches made again without a crossing with a deck built in no kit (<see cref="WithNoKit"/>), and road
    /// attempts refused with one, their searches round it spent.</summary>
    public static (int searchedRound, int refused) DecksWithNoKit => (m_noKitSearchedRound, m_noKitRefused);
    /// <summary>Road attempts refused with a crossing with an end no way of meeting reaches, its searches round it spent.</summary>
    public static int BridgeEndsUnmet => m_bridgeEndsUnmet;
    /// <summary>Searches again round a crossing, past the staircase retries.</summary>
    internal const int CrossingRetries = 3;
    /// <summary>Told of every road piece a generated road stores, with the road's label: for offline maps and the
    /// viaduct tests. Called from island workers.</summary>
    public static Action<RoadSpatialGrid.PlannedPath, string?>? PieceCommitted;

    /// <summary>What a road's committed piece is handed to: the debug record of its owner (<see cref="RoadOwners"/>), then
    /// <see cref="PieceCommitted"/>.</summary>
    private static Action<RoadSpatialGrid.PlannedPath> Committed(string? label, string kind) => plan =>
    {
        RoadOwners.Record(label, kind, plan.Points);
        PieceCommitted?.Invoke(plan, label);
    };

    /// <summary>Told of every stretch of a generated road taken back out of the network after its pieces were stored
    /// (<see cref="TrimSecondWaysIn"/>), with the road's label and the points that went: what <see cref="PieceCommitted"/> was
    /// told of those points no longer stands. Called from island workers.</summary>
    public static Action<string?, IReadOnlyCollection<Vector2>>? PieceTrimmed;

    /// <summary>The undoing of <see cref="Committed"/> for a stretch of road <paramref name="label"/> taken back
    /// (<see cref="TrimSecondWaysIn"/>): its owner's debug record (<see cref="RoadOwners"/>) forgets those points, then
    /// <see cref="PieceTrimmed"/>.</summary>
    private static void Trimmed(string? label, IReadOnlyCollection<Vector2> gone)
    {
        RoadOwners.Forget(label, gone);
        PieceTrimmed?.Invoke(label, gone);
    }
    private static int m_viaductsLaid, m_underDeckRefused;
    /// <summary>Flights off viaduct decks laid with their roads.</summary>
    private static int m_deckFlights;
    /// <summary>Of <see cref="m_deckFlights"/>, those off a crossing that is no viaduct.</summary>
    private static int m_bridgeDeckFlights;


    /// <summary>The viaduct the last plan on this thread was refused with for a stub of road between it and another
    /// structure (StructureEnds.IsStub), or null.</summary>
    [System.ThreadStatic] internal static RoadCrossing? LastStubBetween;

    /// <summary>Land pieces stand no lower than <see cref="RoadWater.DryFloor"/>.</summary>
    internal const float LandFloor = RoadWater.DryFloor;

    /// <summary>The floor a raised ford's road stands on: dry land's over standing water, a landing's over a river.</summary>
    internal static float RaisedFordFloor(RoadCrossing c) => c.Shallow ? RoadWater.DryFloor : RoadWater.LandingFloor;

    /// <summary>The height a raised ford (<paramref name="c"/>, a road's own, not shared) and the road on land meet at on its
    /// bank <paramref name="bank"/>: the ground there, no lower than the ford's raised floor (<see cref="RaisedFordFloor"/>).
    /// Both pieces are held there, so the road on land climbs to the raised floor within the cap or is refused, never left
    /// a step below it at its own floor (BRIEF-RULES 17). Null for any other crossing.</summary>
    internal static float? RaisedBankHeight(RoadCrossing? c, Vector2 bank) =>
        c != null && c.Kind == CrossingKind.Ford && c.Style == FordStyle.Raise && !c.Shared
            ? Mathf.Max(GroundBeforeRoads(bank.x, bank.y, GenerationWorld), RaisedFordFloor(c))
            : null;

    /// <summary>Whether <paramref name="c"/> is a raised ford of this road with a bank on the levelled stretch of one of
    /// <paramref name="ends"/> (within <see cref="StructureEnds.ApronLength"/> of its foot): that stretch is planned over it
    /// (PlanPieces).</summary>
    internal static bool RaisedOnALevelledEnd(RoadCrossing c, IEnumerable<(StructureEnds.End near, StructureEnds.End far)> ends)
    {
        if (c.Kind != CrossingKind.Ford || c.Style != FordStyle.Raise || c.Shared) return false;
        foreach (var (near, far) in ends)
            if (OnALevelledEnd(c, near) || OnALevelledEnd(c, far)) return true;
        return false;
    }

    /// <summary>Whether a bank of <paramref name="c"/>, a crossing that is road, stands on the levelled stretch of
    /// <paramref name="end"/>: within <see cref="StructureEnds.ApronLength"/> of its foot (RoadSpatialGrid.LevelledEnds).</summary>
    private static bool OnALevelledEnd(RoadCrossing c, StructureEnds.End end) => OnALevelledEnd(c, end.Meet);

    /// <summary>Whether a bank of <paramref name="c"/> stands on a levelled end whose foot is <paramref name="meet"/>: within
    /// <see cref="StructureEnds.ApronLength"/> of it.</summary>
    private static bool OnALevelledEnd(RoadCrossing c, Vector2 meet) =>
        Vector2.Distance(meet, c.FromEnd?.Meet ?? c.FromBank) < StructureEnds.ApronLength
        || Vector2.Distance(meet, c.ToEnd?.Meet ?? c.ToBank) < StructureEnds.ApronLength;

    /// <summary>The refusal of a road with a waded ford on a structure end's levelled stretch (PlanPieces).</summary>
    internal const string WadeOnALevelledEnd = "a wade on a structure's levelled end";

    /// <summary>A staircase's end this far or further from the junction its road ends at is met by road laid to it.</summary>
    internal const float StairEndReach = 0.75f;

    /// <summary>
    /// A road's stretches to climb before a staircase is laid on them, for the planner to say whether its stretches of road are refused
    /// whatever staircases are laid (PlanPieces' climbs): null where one with both ends known is (planned as it will be), else no
    /// pieces and, in <see cref="Refused"/>, the climbs whose road up to them is: at no height at the climb, and at every height
    /// tried there (<see cref="EndHeights"/>). Asked of some of those again, on their stretches moved (<see cref="Asked"/>), null
    /// where one of them is refused so too. A stretch of road that starts at a climb is not judged: a road's line is shaped forward
    /// from its first point (RoadPathPull.Pull, RoadWiggle.Resample and the sway's phase), and where the staircase ends is not known.
    /// </summary>
    internal sealed class OpenClimbs
    {
        /// <summary>The heights over and under the ground a staircase's end is tried at: every half metre to the most the terrain moves
        /// (RoadConstants.TerrainDeltaMax), nearest the ground first. A road that could be planned only between two of them is
        /// refused all the same.</summary>
        internal static readonly float[] EndHeights = Enumerable.Range(0, 1 + 4 * (int)RoadConstants.TerrainDeltaMax)
            .Select(k => (k % 2 == 1 ? 0.5f : -0.5f) * ((k + 1) / 2)).ToArray();
        /// <summary>Each stretch, as indices of the road's path.</summary>
        public readonly List<(int from, int to)> Stretches;
        /// <summary>The climbs whose road up to them is asked; null for all.</summary>
        public readonly IReadOnlyCollection<int>? Asked;
        public readonly List<int> Refused = new();
        public OpenClimbs(List<(int from, int to)> stretches, IReadOnlyCollection<int>? asked = null) => (Stretches, Asked) = (stretches, asked);
    }

    /// <param name="locations">The locations the road's own ends arrive at (RoadLocationProtection.Targets): its first piece's start
    /// and its last piece's end.</param>
    /// <param name="climbs">Stretches a staircase is still to be laid on (<see cref="OpenClimbs"/>): whether the road is refused
    /// whatever is laid there, in place of its pieces.</param>
    private static List<RoadSpatialGrid.PlannedPath>? PlanPieces(
        List<Vector2> path, List<RoadCrossing> crossings, float width, RoadRules rules, float? startGround, float? endGround,
        List<RoadStairSpan>? stairs, RoadLocationProtection.Targets locations,
        ICollection<RoadCrossing>? failedCrossings, OpenClimbs? climbs = null)
    {
        // Every piece is worked out before any of it is stored. A piece can be
        // refused - too steep to build - and a road stored up to the river it
        // cannot come back from is a paved stretch ending in open ground.
        // A piece's ends may be held at a height: the road's own ends where they
        // meet a location, and the ends of a staircase, which the road meets level.
        var pieces = new List<(List<Vector2> points, bool followTerrain, float minHeight, float? startHeight, float? endHeight)>();
        var pieceCrossings = new Dictionary<int, (RoadCrossing? from, RoadCrossing? to)>();
        // The ends of each piece held at a structure's end, past its levelled stretch (RoadSpatialGrid.StructureEndsHeld), by
        // the piece's index: the road climbs out of them at the cap, as the end's landing was judged.
        var heldAtEnds = new Dictionary<int, (bool start, bool end)>();
        var between = new List<(List<Vector2> points, float from, float to, RoadCrossing? fromCrossing, RoadCrossing? toCrossing)>();
        // A stretch of road to or from a structure's end is planned as two pieces, split where its levelled stretch starts
        // (StructureEnds.ApronLength along the road from the foot, the joining piece beyond it): the road up to it, held there
        // at the meeting height, and the levelled stretch itself (the stairs' rule: the road runs to the structure at its
        // height). One piece, the grade limiter spread the climb to a rim into the apron and tilted it (most viaduct ends a
        // little off level, seven a step or more).
        // The staircase each piece starts from (at its To end) and ends at (its From end), by the piece's index: marked on
        // its plan (RoadSpatialGrid.PlannedPath.StairAtStart, StairAtEnd), the road that meets that staircase's end.
        var startsAtStair = new Dictionary<int, RoadStairSpan>();
        var endsAtStair = new Dictionary<int, RoadStairSpan>();
        // A piece whose start is the end of the piece before it, split from it at a raised ford's far bank (AddLandPieces):
        // held at the height that piece ends at, so the two meet.
        var continues = new HashSet<int>();
        // The pieces that are raised fords (their arcs judged by the raise, RoadSpatialGrid.RaisedFordFloor).
        var raisedFords = new HashSet<int>();
        // The raised fords planned as a structure end's land (below), by their banks' path points, at their floors.
        var raisedOnAnEnd = new List<(Vector2 from, Vector2 to, float floor)>();
        void AddLand(List<Vector2> land, float? startH, float? endH, bool startEnd, bool endEnd, float startOverlap, float endOverlap,
            RoadStairSpan? fromStair = null, RoadStairSpan? toStair = null, RoadCrossing? fromCrossing = null, RoadCrossing? toCrossing = null)
        {
            int first = pieces.Count;
            AddLandPieces(land, startH, endH, startEnd, endEnd, startOverlap, endOverlap, fromCrossing, toCrossing);
            if (pieces.Count == first) return;
            if (fromStair != null) startsAtStair[first] = fromStair;
            if (toStair != null) endsAtStair[pieces.Count - 1] = toStair;
        }
        // A land stretch is planned as one continuous piece (split only at raised fords, if any): RoadSpatialGrid holds the
        // JoinOverlap under each structure's joining piece flat and lands the road from its meeting point by RoadPitches.LandEnd.
        void AddLandPieces(List<Vector2> land, float? startH, float? endH, bool startEnd, bool endEnd, float startOverlap, float endOverlap,
            RoadCrossing? fromCrossing, RoadCrossing? toCrossing)
        {
            int last = land.Count - 1;
            // Each raised ford on this land: the range of land indices at its floor.
            var raised = new List<(int a, int b, float floor)>();
            foreach (var (fordFrom, fordTo, floor) in raisedOnAnEnd)
            {
                int a = land.IndexOf(fordFrom), b = land.IndexOf(fordTo);
                if (a < 0 && b < 0) continue;
                if (a < 0) a = b;
                if (b < 0) b = a;
                if (a > b) (a, b) = (b, a);
                bool onHead = startEnd && Vector2.Distance(land[0], land[a]) <= StructureEnds.ApronLength + startOverlap;
                bool onTail = endEnd && Vector2.Distance(land[last], land[b]) <= StructureEnds.ApronLength + endOverlap;
                raised.Add((onHead ? 0 : a, onTail ? last : b, floor));
            }
            float FloorOver(int s, int e)
            {
                float floor = LandFloor;
                foreach (var (a, b, f) in raised)
                    if (a < e && b > s) floor = Mathf.Max(floor, f);
                return floor;
            }
            var cuts = new SortedSet<int> { 0, last };
            foreach (var (a, b, _) in raised)
            {
                if (a > 0 && a < last) cuts.Add(a);
                if (b > 0 && b < last) cuts.Add(b);
            }
            int[] at = cuts.ToArray();
            for (int k = 0; k + 1 < at.Length; k++)
            {
                int s = at[k], e = at[k + 1];
                if (k > 0) continues.Add(pieces.Count);
                pieceCrossings[pieces.Count] = (k == 0 ? fromCrossing : null, k + 2 == at.Length ? toCrossing : null);
                if ((k == 0 && startEnd && startH.HasValue) || (k + 2 == at.Length && endEnd && endH.HasValue))
                    heldAtEnds[pieces.Count] = (k == 0 && startEnd && startH.HasValue, k + 2 == at.Length && endEnd && endH.HasValue);
                pieces.Add((land.GetRange(s, e - s + 1), false, FloorOver(s, e), k == 0 ? startH : null, k + 2 == at.Length ? endH : null));
            }
        }
        LastStubBetween = null;

        // What the road is cut at, in path order: river crossings and staircases. Every crossing's ends are the one owner's
        // (StructureEnds.MeetEnds), which brought the path to them: a structure's at its crossing's FromIndex and ToIndex,
        // where the road ends at the end's foot at its height, landing by RoadPitches.LandEnd (RoadSpatialGrid.LevelledEnds),
        // and runs on under the joining piece (StructureEnds.JoinOverlap), unpainted under stairs; a
        // crossing that is road at its banks.
        var gaps = new List<(int from, int to, Vector2 fromPoint, Vector2 toPoint, Vector2? fromLand, Vector2? toLand, float? fromHeight, float? toHeight, RoadCrossing? crossing, RoadStairSpan? stair, bool climb)>();
        var levelled = new List<(Vector2 at, float height)>();
        var overlaps = new List<(Vector2 at, float overlap)>();
        var ups = new Dictionary<RoadCrossing, (StructureEnds.End near, StructureEnds.End far)>();
        foreach (RoadCrossing c in crossings)
        {
            if (MeetsTheRoad(c, rules))
            {
                var (near, far) = BridgeStructures.Ends(c, GenerationWorld, rules);
                ups[c] = (near, far);
                // Each landed at the height the end rule landed it (RoadCrossing.FromLanding, ToLanding: its own, or a landing it shares).
                // An end met for a staircase off the deck's row (RowStairs) has no apron: no road is levelled at it.
                float fromLanding = c.FromLanding ?? near.MeetHeight, toLanding = c.ToLanding ?? far.MeetHeight;
                if (!c.FromRowStairs)
                {
                    levelled.Add((near.Joint, fromLanding));
                    overlaps.Add((near.Joint, near.Overlap));
                }
                if (!c.ToRowStairs)
                {
                    levelled.Add((far.Joint, toLanding));
                    overlaps.Add((far.Joint, far.Overlap));
                }
                gaps.Add((c.FromIndex, c.ToIndex, near.Meet, far.Meet, null, null, fromLanding, toLanding, c, null, false));
            }
            else gaps.Add((c.FromIndex, c.ToIndex, c.FromEnd?.Meet ?? c.FromBank, c.ToEnd?.Meet ?? c.ToBank, c.FromLand, c.ToLand, null, null, c, null, false));
        }
        if (stairs != null)
            foreach (RoadStairSpan st in stairs)
                gaps.Add((st.FromIndex, st.ToIndex, st.FromPoint, st.ToPoint, null, null, st.FromHeight, st.ToHeight, null, st, false));
        if (climbs != null)
            foreach (var (from, to) in climbs.Stretches)
                gaps.Add((from, to, path[from], path[to], null, null, null, null, null, null, true));
        // A raised ford is road (BridgeStructures.Ends): one with a bank on a structure end's levelled stretch (its last
        // ApronLength to the foot, RoadSpatialGrid.LevelledEnds) is planned as that stretch's land, at its own floor where
        // that is over the land's, so the stretch reaches over it as the end was met (StructureEnds.MeetEnds: a ford that is
        // road at the bound of an end's approach carries it). A piece of its own, its road stood at the raise's floor right
        // under the end, a step or more off it with no stairs.
        // Each by its banks' path points (the land keeps them), at its floor (AddLandPieces).
        foreach (RoadCrossing c in crossings)
            if (RaisedOnALevelledEnd(c, ups.Values))
                raisedOnAnEnd.Add((path[Mathf.Clamp(c.FromIndex, 0, path.Count - 1)], path[Mathf.Clamp(c.ToIndex, 0, path.Count - 1)], RaisedFordFloor(c)));
        if (raisedOnAnEnd.Count > 0) gaps.RemoveAll(g => g.crossing != null && RaisedOnALevelledEnd(g.crossing, ups.Values));
        // A waded ford is the bed's own surface: an end whose levelled stretch reaches one cannot be met level, nor by its
        // stairs. The structure is not built with this road and the road is searched again without it, as with a stub of
        // road between two structures (below); one another road built stands, and the road is refused.
        foreach (RoadCrossing c in crossings)
        {
            if (c.Kind != CrossingKind.Ford || c.Style != FordStyle.Wade || c.Shared) continue;
            foreach (var up in ups)
            {
                RoadCrossing structure = up.Key;
                if ((!structure.FromRowStairs && OnALevelledEnd(c, up.Value.near)) || (!structure.ToRowStairs && OnALevelledEnd(c, up.Value.far)))
                {
                    RoadSpatialGrid.LastRefusal = WadeOnALevelledEnd;
                    if (!structure.Shared) failedCrossings?.Add(structure);
                    if (RoadsLog) Log.LogDebug(FormattableString.Invariant($"[BRIDGES] a wade {c.FromBank} -> {c.ToBank} on the levelled end of the crossing {structure.FromBank} -> {structure.ToBank}, which {(structure.Shared ? "stands: the road is refused" : "is not built with this road")}"));
                    return null;
                }
            }
        }
        // Stable by start: crossings keep the order Detect gave them.
        gaps = gaps.Select((g, i) => (g, i)).OrderBy(x => x.g.from).ThenBy(x => x.i).Select(x => x.g).ToList();

        if (gaps.Count == 0)
        {
            pieces.Add((path, false, LandFloor, null, null));
        }
        else
        {
            int cursor = 0;
            Vector2? resumeAt = null, resumeLand = null, resumeJoint = null;
            // What a piece runs from and to, where both are structures (a staircase, or a bridge end the owner meets).
            RoadCrossing? resumeCrossing = null, resumeTreatment = null;
            StructureEnds.End? resumeEnd = null;
            float? resumeHeight = null;
            // A staircase ends where its layout ended, up to a few metres from the
            // path point it aimed at: the road ends and starts there instead of
            // running on to that point and doubling back (a hairpin was refused).
            bool resumeOnStair = false, resumeClimb = false;
            RoadStairSpan? resumeStair = null;
            foreach (var gap in gaps)
            {
                // Two crossings on one road can overlap on the path: a bridge's
                // banks walk out to the bank tops and a swamp bridge's on to dry
                // ground, so one crossing's span can reach past the start of the
                // next. A crossing the previous one already spans has nothing left
                // to paint, and one that merely starts inside it has no land in
                // front of it.
                if (gap.to <= cursor)
                    continue;

                List<Vector2> land = gap.from > cursor
                    ? path.GetRange(cursor, gap.from - cursor + 1)
                    : new List<Vector2>();
                // A staircase starts at its own first point, not at the path point it was laid from: that point is dropped
                // where it is still the stretch's last (never a meeting point or apron the stretch was brought to).
                Vector2? stepFrom = gap.crossing == null && gap.from > cursor ? path[gap.from] : null;
                if (resumeLand.HasValue && (land.Count == 0 || Vector2.Distance(resumeLand.Value, land[0]) > 0.5f))
                    land.Insert(0, resumeLand.Value);
                if (resumeOnStair && land.Count > 1) land.RemoveAt(0);
                if (resumeEnd is StructureEnds.End re && land.Count > 1 && Vector2.Dot(land[0] - re.Meet, re.RoadUp) > 0f) land.RemoveAt(0);
                if (resumeAt.HasValue && (land.Count == 0 || Vector2.Distance(resumeAt.Value, land[0]) > 0.5f))
                    land.Insert(0, resumeAt.Value);
                if (resumeJoint is Vector2 rj && (land.Count < 2 || Vector2.Distance(rj, land[0]) > 0.5f)) land.Insert(0, rj);
                // A deck end walked in off land: the road runs on over the strip.
                if (gap.fromLand is Vector2 fromLand && land.Count > 0 && Vector2.Distance(fromLand, land[land.Count - 1]) > 0.5f)
                    land.Add(fromLand);
                if (stepFrom is Vector2 sf && land.Count > 1 && land[land.Count - 1] == sf) land.RemoveAt(land.Count - 1);
                if (gap.crossing != null && !gap.crossing.FromRowStairs && ups.TryGetValue(gap.crossing, out var nearEnd) && land.Count > 1
                    && Vector2.Dot(land[land.Count - 1] - nearEnd.near.Meet, nearEnd.near.RoadUp) > 0f)
                    land.RemoveAt(land.Count - 1);
                Vector2 endAt = gap.fromPoint;
                float? endHeight = gap.fromHeight ?? RaisedBankHeight(gap.crossing, gap.fromPoint);
                if (land.Count > 0 && Vector2.Distance(endAt, land[land.Count - 1]) > 0.5f)
                    land.Add(endAt);
                // On under the joining piece (StructureEnds.JoinOverlap): the road ends under the deck's end module or the
                // bottom step, levelled at the meeting height, so the structure stands on it (not at a RowStairs end, where the
                // staircase leaves the deck edge directly with no road between).
                if (endHeight.HasValue && gap.crossing != null && !gap.crossing.FromRowStairs && ups.TryGetValue(gap.crossing, out var joinEnds) && land.Count > 0
                    && (land.Count < 2 || Vector2.Distance(joinEnds.near.Joint, land[land.Count - 1]) > 0.5f))
                    land.Add(joinEnds.near.Joint);
                // A deck-row staircase leaves its viaduct's deck edge directly with no road between them.
                bool deckJoin = (resumeTreatment is { ToRowStairs: true } && (gap.stair?.DeckTop != null || gap.climb && gap.from == resumeTreatment.ToIndex))
                    || ((resumeStair?.DeckTop != null || resumeClimb && cursor == gap.crossing?.FromIndex) && gap.crossing is { FromRowStairs: true });
                if (land.Count >= 2 && !deckJoin)
                {
                    RoadCrossing? toCrossing = gap.crossing != null && ups.ContainsKey(gap.crossing) ? gap.crossing : null;
                    bool toHasApron = toCrossing != null && !toCrossing.FromRowStairs;
                    float startOverlap = resumeEnd?.Overlap ?? 0f;
                    float endOverlap = toHasApron ? ups[toCrossing!].near.Overlap : 0f;
                    float? pieceStartH = resumeHeight, pieceEndH = endHeight;
                    // A staircase laid after MeetEnds beside a structure end: ask the one structure-end owner
                    // (StructureEnds.SharedHeldLanding) whether they share one landing height.
                    if (pieceStartH.HasValue && pieceEndH.HasValue
                        && ((resumeJoint.HasValue && gap.stair != null) || (resumeStair != null && toHasApron)))
                    {
                        float landLen = 0f;
                        for (int k = 1; k < land.Count; k++) landLen += Vector2.Distance(land[k - 1], land[k]);
                        bool structAtStart = resumeJoint.HasValue;
                        float structH = structAtStart ? pieceStartH.Value : pieceEndH.Value;
                        float stairH = structAtStart ? pieceEndH.Value : pieceStartH.Value;
                        float structOverlap = structAtStart ? startOverlap : endOverlap;
                        if (StructureEnds.SharedHeldLanding(structH, stairH, Mathf.Max(0f, landLen - structOverlap), rules) is float shared)
                        {
                            pieceStartH = pieceEndH = shared;
                            Vector2 structJoint = structAtStart ? resumeJoint!.Value : ups[toCrossing!].near.Joint;
                            for (int k = 0; k < levelled.Count; k++)
                                if ((levelled[k].at - structJoint).sqrMagnitude < 0.25f) { levelled[k] = (levelled[k].at, shared); break; }
                        }
                    }
                    if (pieceStartH.HasValue && pieceEndH.HasValue)
                        between.Add((land, pieceStartH.Value, pieceEndH.Value, resumeCrossing, toCrossing));
                    AddLand(land, pieceStartH, pieceEndH, resumeJoint.HasValue, toHasApron, startOverlap, endOverlap, resumeStair, gap.stair, resumeTreatment, gap.crossing);
                }

                // A bridge or a spanned ford is left to its pieces: nothing is
                // leveled or painted over the water. Nor on a staircase.
                // A shared crossing is carried by the road that built it: only the land up to its banks is ours.
                RoadCrossing? crossing = gap.crossing;
                if (crossing != null && crossing.Kind == CrossingKind.Ford && crossing.Style != FordStyle.Span && !crossing.Shared)
                {
                    pieceCrossings[pieces.Count] = (crossing, crossing);
                    List<Vector2> ford = new() { gap.fromPoint };
                    for (int k = Mathf.Max(crossing.FromIndex + 1, cursor + 1); k < crossing.ToIndex; k++)
                        ford.Add(path[k]);
                    ford.Add(gap.toPoint);
                    if (ford.Count >= 2 && crossing.Style == FordStyle.Wade)
                    {
                        // The crossing owner supplies the waded surface, including a standing pool's submerged floor.
                        var (followTerrain, floor) = RoadCrossingDetector.WadeSurface(crossing.Shallow, RoadWater.DepthOver(crossing.RiverbedHeight));
                        pieces.Add((ford, followTerrain, floor, null, null));
                    }
                    else if (ford.Count >= 2)
                    {
                        raisedFords.Add(pieces.Count);
                        pieces.Add((ford, false, RaisedFordFloor(crossing), RaisedBankHeight(crossing, gap.fromPoint), RaisedBankHeight(crossing, gap.toPoint)));
                    }
                }

                resumeTreatment = gap.crossing;
                resumeAt = gap.toPoint;
                resumeLand = gap.toLand;
                resumeHeight = gap.toHeight ?? RaisedBankHeight(gap.crossing, gap.toPoint);
                resumeCrossing = gap.crossing != null && ups.ContainsKey(gap.crossing) ? gap.crossing : null;
                resumeOnStair = gap.crossing == null;
                resumeClimb = gap.climb;
                resumeStair = gap.stair;
                resumeEnd = gap.crossing != null && !gap.crossing.ToRowStairs && ups.TryGetValue(gap.crossing, out var farEnds) ? farEnds.far : null;
                resumeJoint = resumeEnd?.Joint;
                cursor = gap.to;
            }

            int tailStart = Mathf.Min(cursor, path.Count - 1);
            List<Vector2> tail = path.GetRange(tailStart, path.Count - tailStart);
            // A staircase at the path's last index ends the road there: no stub of road from its end back to the path point
            // (short, possibly steep or doubled back, it could cost the road its stairs). Kept only where it
            // is all the road there is.
            bool endsOnStair = resumeOnStair && tail.Count == 1 && pieces.Count > 0;
            // But where the road ends on another road (a junction) and the staircase's layout ended short of it, the road is
            // laid from the staircase's end to the junction: the staircase meets the road it joins. Laid like any road, it
            // is held to the junction's height (HoldToNetwork).
            if (endsOnStair && resumeAt is Vector2 stairEnd && Vector2.Distance(stairEnd, tail[0]) > StairEndReach
                && RoadSpatialGrid.TryGetRoadHeightWithin(tail[0], rules.RoadSnap, out _))
                endsOnStair = false;
            if (resumeOnStair && tail.Count > 1) tail.RemoveAt(0);
            if (resumeEnd is StructureEnds.End reTail && tail.Count > 1 && Vector2.Dot(tail[0] - reTail.Meet, reTail.RoadUp) > 0f) tail.RemoveAt(0);
            if (resumeLand.HasValue && Vector2.Distance(resumeLand.Value, tail[0]) > 0.5f)
                tail.Insert(0, resumeLand.Value);
            if (resumeAt.HasValue && Vector2.Distance(resumeAt.Value, tail[0]) > 0.5f)
                tail.Insert(0, resumeAt.Value);
            if (resumeJoint is Vector2 tj && (tail.Count < 2 || Vector2.Distance(tj, tail[0]) > 0.5f)) tail.Insert(0, tj);
            if (tail.Count >= 2 && !endsOnStair)
                AddLand(tail, resumeHeight, null, resumeJoint.HasValue, false, resumeEnd?.Overlap ?? 0f, 0f, resumeStair, fromCrossing: resumeTreatment);
        }

        if (pieces.Count == 0)
            return null;

        // Between two structures (a crossing's end and a staircase, or two crossings' ends), no stub of road. A stretch
        // shorter than StructureEnds.StubLength is one level landing at the joining height: where both share it
        // (StructureEnds.SharesLanding) it is that; further apart the road is not planned so (the stretch is levelled to the crossing's end all the
        // way, and a staircase's foot is always at the road's height where it starts). A crossing this road builds is not
        // built with it, and the road is searched again without it (GenerateRoadCore); another road's is met as it stands.
        // Two staircases of one road keep their own meeting (StairChain).
        foreach (var (points, fromH, toH, from, to) in between)
        {
            RoadCrossing? structure = from ?? to;
            if (structure == null) continue;
            if (StructureEnds.IsStub(points, fromH, toH) is string stub)
            {
                RoadSpatialGrid.LastRefusal = "a stub of road between two structures";
                RoadCrossing? own = from != null && !from.Shared ? from : to != null && !to.Shared ? to : null;
                LastStubBetween = own;
                if (from != null && !from.Shared) failedCrossings?.Add(from);
                if (to != null && !to.Shared && to != from) failedCrossings?.Add(to);
                if (RoadsLog) Log.LogDebug(FormattableString.Invariant($"[BRIDGES] {stub} at ({points[0].x:F1}, {points[0].y:F1}); the crossing {structure.FromBank} -> {structure.ToBank} {(own != null ? "is not built with this road" : "stands: the road is refused")}"));
                return null;
            }
        }

        // Only the road's own two ends meet a location. Every join in between
        // is a river bank, which meets the natural ground as it always did, or
        // the end of a staircase, which the road meets at the stair's height.
        var plans = new List<RoadSpatialGrid.PlannedPath>(pieces.Count);
        System.Func<Vector2, float>? ground = StripGround(crossings, width);
        if (t_reverseJoin is { IsLandingTier: true, Placed: PlacedLocation revPlaced }
            && locations.Into is Vector2 into && revPlaced.Centre == into)
        {
            var baseGround = ground;
            float intoRing = ReverseShapeRing(revPlaced, t_reverseJoin.ChosenShape ?? revPlaced.Shape, PlacedLocationShape.Walker.Road(width));
            float intoRing2 = intoRing * intoRing;
            WorldGenerator? world = GenerationWorld;
            ground = q => (q - revPlaced.Centre).sqrMagnitude <= intoRing2
                ? revPlaced.Ground(q.x, q.y)
                : world != null ? RoadSpatialGrid.SearchGround(q, baseGround, world) : baseGround != null ? baseGround(q) : revPlaced.Ground(q.x, q.y);
        }
        // Each structure's end the road was brought to (StructureEnds.MeetEnds) stays on it: the point under its joining
        // piece, its foot and its apron, on its line; and its last ApronLength to each is levelled to it.
        List<Vector2>? feet = null;
        var ends = new List<StructureEnds.End>();
        foreach (var kv in ups)
        {
            RoadCrossing c = kv.Key;
            var (near, far) = kv.Value;
            foreach (var (end, rowStairs) in new[] { (near, c.FromRowStairs), (far, c.ToRowStairs) })
            {
                if (rowStairs) continue;
                (feet ??= new List<Vector2>()).AddRange(new[] { end.Joint, end.Meet, end.Meet - end.RoadUp * StructureEnds.PadTurn, end.Meet - end.RoadUp * (StructureEnds.ApronLength * 0.5f), end.Apron });
                ends.Add(end);
            }
        }
        RoadSpatialGrid.HeldPoints = feet;
        RoadSpatialGrid.LevelledEnds = levelled.Count > 0 ? levelled : null;
        RoadSpatialGrid.LevelledOverlaps = overlaps.Count > 0 ? overlaps : null;
        // Where a staircase starts: each staircase's foot (its lower end), which a piece is held at, and the top of each it lays
        // (never the viaduct deck edge of a deck-row staircase, which has no road or start pad).
        var stairFeet = new List<Vector2>();
        if (stairs != null)
            foreach (RoadStairSpan st in stairs)
            {
                bool AtDeck(Vector2 p) => st.DeckTop is { } dt && Vector2.Distance(p, dt.Edge) <= 0.5f;
                Vector2 lower = st.FromHeight <= st.ToHeight ? st.FromPoint : st.ToPoint;
                Vector2 upper = st.FromHeight <= st.ToHeight ? st.ToPoint : st.FromPoint;
                if (!AtDeck(lower)) stairFeet.Add(lower);
                // And its top where it lays its own (a pad is laid there, level at the top's height, RoadStairRuns.StartPads):
                // the road starting again there lands on it as at a foot.
                if (!st.Existing && !AtDeck(upper)) stairFeet.Add(upper);
            }
        bool AtAFoot(Vector2 p) => stairFeet.Exists(f => (f - p).sqrMagnitude < 0.25f);
        // Each end of piece i where a staircase starts (RoadSpatialGrid.StairStarts): held at a foot.
        (bool start, bool end) StairStartsOf(int i) => (
            pieces[i].startHeight != null && AtAFoot(pieces[i].points[0]),
            pieces[i].endHeight != null && AtAFoot(pieces[i].points[pieces[i].points.Count - 1]));
        // Piece i planned (on <paramref name="line"/> where the bend owner shaped it with its neighbours, RoadSpatialGrid.Preshaped), its
        // start held where the piece before it (<paramref name="before"/>) ends where it continues that one; null with its refusal.
        RoadSpatialGrid.PlannedPath? PlanPiece(int i, RoadSpatialGrid.PlannedPath? before, List<Vector2>? line = null)
        {
            // The road's own ends held at a location's ground end on a level landing (RoadSpatialGrid.LocationEnds).
            RoadSpatialGrid.LocationEnds = (i == 0 && pieces[i].startHeight == null && startGround.HasValue,
                i == pieces.Count - 1 && pieces[i].endHeight == null && endGround.HasValue);
            // And so does an end held at a staircase's foot, where the landing fits (else within the cap into it); there, and
            // at an end an approach may start from, no tight switchback narrows the road (RoadSpatialGrid.StairStarts).
            RoadSpatialGrid.StairStarts = StairStartsOf(i);
            RoadSpatialGrid.StructureEndsHeld = heldAtEnds.TryGetValue(i, out var held) ? held : default;
            RoadSpatialGrid.RaisedFordFloor = raisedFords.Contains(i) ? pieces[i].minHeight : null;
            try
            {
                float? pieceStart = pieces[i].startHeight ?? (continues.Contains(i) && before != null ? before.Heights[before.Heights.Count - 1] : i == 0 ? startGround : null);
                float? pieceEnd = pieces[i].endHeight ?? (i == pieces.Count - 1 ? endGround : null);
                // Where MeetEnds landed a structure end at a shared landing with the road's own held end (Location ground),
                // aim that held end at the committed shared landing height so both ends of the landing meet level.
                if (i == 0 && pieces[i].startHeight == null && pieceStart is float sg
                    && pieceCrossings.TryGetValue(i, out var pc0) && pc0.to is RoadCrossing tc
                    && tc.FromLanding is float fl && ups.TryGetValue(tc, out var tEnds)
                    && FloatBits.Abs(fl - tEnds.near.MeetHeight) > 1e-4f && StairLayout.Walkable(fl, sg))
                    pieceStart = fl;
                if (i == pieces.Count - 1 && pieces[i].endHeight == null && pieceEnd is float eg
                    && pieceCrossings.TryGetValue(i, out var pcLast) && pcLast.from is RoadCrossing fc
                    && fc.ToLanding is float tl && ups.TryGetValue(fc, out var fEnds)
                    && FloatBits.Abs(tl - fEnds.far.MeetHeight) > 1e-4f && StairLayout.Walkable(tl, eg))
                    pieceEnd = tl;
                RoadSpatialGrid.PlannedPath? plan = RoadSpatialGrid.PlanRoadPath(
                    line ?? pieces[i].points, width, GenerationWorld, rules,
                    pieceStart, pieceEnd,
                    pieces[i].followTerrain, pieces[i].minHeight, ground,
                    new RoadLocationProtection.Targets(i == 0 ? locations.Start : null, i == pieces.Count - 1 ? locations.End : null, locations.Into));
                if (plan == null) return null;
                // A waded ford is painted on the bed, which is never levelled (RoadSpatialGrid.PlanRoadPath skips the grade there):
                // its profile as planned, every route point between its banks, meets the cap through the one grade judge
                // (RoadSpatialGrid.WorstOverLimit), or the crossing is not waded and the pool gives it its next treatment
                // (failedCrossings: BRIEF-RULES 17). The bank-to-bank chord (RoadCrossingDetector.WadeBanksWithinGrade) did not see
                // a curve or a rise in the bed between.
                if (pieces[i].followTerrain && RoadSpatialGrid.WorstOverLimit(plan.Points, plan.Heights, null, RoadGrade.Configured,
                        RoadSpatialGrid.RoadStep(width)) is int steep && steep >= 0)
                {
                    RoadSpatialGrid.LastRefusal = WadeOverCapRefusal;
                    RoadSpatialGrid.RefusedAt = plan.Points[steep];
                    Log.LogDebug(FormattableString.Invariant($"Road refused: a waded ford's bed climbs past the {RoadGrade.Configured:P0} cap at ({plan.Points[steep].x:F1}, {plan.Points[steep].y:F1})"));
                    return null;
                }
                // Past an end's stairs' foot the road is levelled under them but not painted; under a deck met level it is painted on.
                plan.Unpainted = StructureEnds.Unpainted(plan.Points, ends, width * 0.5f);
                plan.StairAtStart = startsAtStair.TryGetValue(i, out RoadStairSpan? startStair) ? (startStair!, true) : null;
                plan.StairAtEnd = endsAtStair.TryGetValue(i, out RoadStairSpan? endStair) ? (endStair!, false) : null;
                (plan.CrossingAtStart, plan.CrossingAtEnd) = pieceCrossings.TryGetValue(i, out var onCrossings) ? onCrossings : default;
                return plan;
            }
            finally
            {
                RoadSpatialGrid.LocationEnds = default;
                RoadSpatialGrid.StairStarts = default;
                RoadSpatialGrid.StructureEndsHeld = default;
                RoadSpatialGrid.RaisedFordFloor = null;
            }
        }
        // Adds piece i's crossings to those whose failure refused the road, the one its refusal stands at where it says.
        void NameItsCrossings(int i)
        {
            if (!pieceCrossings.TryGetValue(i, out var failed)) return;
            bool addFrom = failed.from != null, addTo = failed.to != null && failed.to != failed.from;
            if (addFrom && addTo
                && (RoadSpatialGrid.LastRefusal == RoadSpatialGrid.LevelledOnARoadRefusal
                    || RoadSpatialGrid.LastRefusal == "held to a road over the grade cap")
                && RoadSpatialGrid.SaidAt is Vector2 at && pieces[i].points.Count > 0)
            {
                float reach = RoadPitches.StructureLanding(rules) + StructureEnds.JoinOverlap + 1f;
                float dFrom = Vector2.Distance(pieces[i].points[0], at);
                float dTo = Vector2.Distance(pieces[i].points[pieces[i].points.Count - 1], at);
                if (dFrom <= reach && dTo > reach) addTo = false;
                else if (dTo <= reach && dFrom > reach) addFrom = false;
            }
            if (addFrom) failedCrossings?.Add(failed.from!);
            if (addTo) failedCrossings?.Add(failed.to!);
        }
        try
        {
            if (climbs != null)
            {
                // Piece i starts at a staircase not laid yet: not known. Else the climb it ends at, or -1.
                bool FromAClimb(int i) => pieces[i].startHeight == null && climbs.Stretches.Exists(c => path[c.to] == pieces[i].points[0]);
                int ToAClimb(int i) => pieces[i].endHeight != null ? -1 : climbs.Stretches.FindIndex(c => path[c.from] == pieces[i].points[pieces[i].points.Count - 1]);
                // The pieces with both ends known first: one refused settles it at the price of one plan each.
                var known = new RoadSpatialGrid.PlannedPath?[pieces.Count];
                RoadSpatialGrid.PlannedPath? Before(int i) => i > 0 ? known[i - 1] : null;
                // Held at the height the piece before it ends at, where that is not known.
                bool Unheld(int i) => continues.Contains(i) && Before(i) == null;
                for (int i = 0; i < pieces.Count; i++)
                {
                    if (FromAClimb(i) || ToAClimb(i) >= 0 || Unheld(i) || (known[i] = PlanPiece(i, Before(i))) != null) continue;
                    NameItsCrossings(i);
                    return null;
                }
                for (int i = 0; i < pieces.Count; i++)
                {
                    int climb = ToAClimb(i);
                    if (climb < 0 || FromAClimb(i) || climbs.Asked != null && !climbs.Asked.Contains(climb) || Unheld(i) || PlanPiece(i, Before(i)) != null) continue;
                    var piece = pieces[i];
                    Vector2 end = piece.points[piece.points.Count - 1];
                    float onGround = RoadStairRuns.GroundAt(end.x, end.y, GenerationWorld!);
                    var (whyFree, atFree) = (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
                    bool refused = true;
                    foreach (float height in OpenClimbs.EndHeights)
                    {
                        pieces[i] = (piece.points, piece.followTerrain, piece.minHeight, piece.startHeight, onGround + height);
                        if (!(refused = PlanPiece(i, Before(i)) == null)) break;
                    }
                    pieces[i] = piece;
                    if (!refused) continue;
                    climbs.Refused.Add(climb);
                    if (climbs.Asked == null) continue;
                    (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (whyFree, atFree);
                    NameItsCrossings(i);
                    return null;
                }
                return plans;
            }
            for (int i = 0; i < pieces.Count; i++)
            {
                RoadSpatialGrid.PlannedPath? plan = PlanPiece(i, plans.Count > 0 ? plans[plans.Count - 1] : null);
                if (plan == null) { NameItsCrossings(i); return null; }
                plans.Add(plan);
            }
            RoundSeams(rules, plans, pieces.Count, k => pieces[k].followTerrain, StairStartsOf, PlanPiece, ground, width, continues);
        }
        finally
        {
            RoadSpatialGrid.HeldPoints = null;
            RoadSpatialGrid.LevelledEnds = null;
            RoadSpatialGrid.LevelledOverlaps = null;
            RoadSpatialGrid.LocationEnds = default;
            RoadSpatialGrid.StairStarts = default;
        }

        // Where two pieces meet (a ford's waded or raised stretch and the road either side of it), they meet within the grade
        // cap over the gap between them, or within a step (StairLayout.StepUp): a ford's end a step no one walks up is not
        // built. The road is refused with that ford, which is searched round (failedCrossings: BRIEF-RULES 17).
        for (int i = 1; i < plans.Count; i++)
        {
            RoadSpatialGrid.PlannedPath a = plans[i - 1], b = plans[i];
            if (FordSeamMeets(a, b, out float rise)) continue;
            foreach (int k in new[] { i - 1, i })
                if (pieceCrossings.TryGetValue(k, out var met))
                {
                    if (met.from != null) failedCrossings?.Add(met.from);
                    if (met.to != null && met.to != met.from) failedCrossings?.Add(met.to);
                }
            RoadSpatialGrid.LastRefusal = FordEndStepRefusal;
            RoadSpatialGrid.RefusedAt = b.Points[0];
            Log.LogDebug(FormattableString.Invariant($"Road refused: two of its pieces meet {rise:F2} m apart at ({b.Points[0].x:F1}, {b.Points[0].y:F1}), more than a step"));
            return null;
        }
        return plans;
    }

    /// <summary>
    /// Whether two of a road's pieces, <paramref name="a"/> and the next, <paramref name="b"/>, meet at their seam: only where a
    /// ford's waded or raised stretch is one of the two (its piece marked with the ford at both its ends, CrossingAtStart and
    /// CrossingAtEnd; past a bridge, a span or a staircase the structure meets them), the end of one and the start of the other
    /// within <see cref="PiecesMeet"/> (<paramref name="rise"/>, how far apart they stand). The one verdict on a ford's end seam,
    /// for the pieces one plan makes (PlanPieces) and for the seam where a road kept as planned meets the stretch planned again
    /// from its last structure (RoadNetworkGenerator.PlanFromItsLastStructure).
    /// </summary>
    internal static bool FordSeamMeets(RoadSpatialGrid.PlannedPath a, RoadSpatialGrid.PlannedPath b, out float rise)
    {
        rise = 0f;
        if (a.Points.Count == 0 || b.Points.Count == 0) return true;
        static bool FordPiece(RoadSpatialGrid.PlannedPath p) => p.CrossingAtStart is RoadCrossing c && c == p.CrossingAtEnd
            && c.Kind == CrossingKind.Ford && c.Style != FordStyle.Span;
        if (!FordPiece(a) && !FordPiece(b)) return true;
        float gap = Vector2.Distance(a.Points[a.Points.Count - 1], b.Points[0]);
        rise = FloatBits.Abs(a.Heights[a.Heights.Count - 1] - b.Heights[0]);
        return PiecesMeet(rise, gap);
    }

    /// <summary>Why a road is refused where a ford's waded or raised stretch and the road beside it meet more than a step apart
    /// (neither within the grade cap over the gap nor within StairLayout.StepUp), PlanPieces.</summary>
    internal const string FordEndStepRefusal = "a ford's end more than a step from its road";

    /// <summary>Whether two pieces of a road <paramref name="gap"/> apart and <paramref name="rise"/> apart in height meet: within
    /// the grade cap over the gap (float slack only), or within a step (StairLayout.Walkable). Each rule on its own, never the
    /// two allowances summed (BRIEF-RULES 17): summed, a 1.1 m gap passed a 0.585 m rise, a ramp at the cap and a step on top.
    /// The one verdict on a ford's end seam (PlanPieces) and on two of a road's stretches side by side (<see cref="WalkStep"/>).</summary>
    internal static bool PiecesMeet(float rise, float gap) =>
        rise <= RoadGrade.Configured * gap + RoadSpatialGrid.HeldCapMargin || StairLayout.Walkable(rise, 0f);

    /// <summary>Why a road is refused where a waded ford's bed, as planned between its banks, climbs past the grade cap
    /// (PlanPieces): the wade is not built and its crossing gets its next treatment.</summary>
    internal const string WadeOverCapRefusal = "a waded ford's bed over the grade cap";

    /// <summary>
    /// The network's staircases settled on the ground the terrain writer will leave (natural, a placed location's own
    /// levelling, the roads' earthwork and the staircases' cuts): columns carried down where it lies lower than their layout
    /// read, then pieces wholly under it not placed, which the game breaks once it weighs them and drops their resources
    /// (<see cref="BuriedPieces"/>).
    /// Once, after every island is built; with <paramref name="island"/>, that island's alone (a staged island's publish, run
    /// as its worker saw the network: CrossIslandReads.On).
    /// </summary>
    private static void DropBuriedPieces(RoadRules rules, int? island = null)
    {
        WorldGenerator? world = WorldGenerator.instance;
        // The roads were stored since the structures were read (RoadStairRuns.FlightUnderOf, the plans): every one is read again.
        if (island == null) { RoadStairRuns.ForgetFlightBodies(); StructurePlans.ForgetKept(); }
        if (world == null || StairStructures.Runs.Count == 0) return;
        var byPrefab = RoadsLog ? new SortedDictionary<string, int>(StringComparer.Ordinal) : null;
        int dropped = StairStructures.SettleOnFinishedGround(StructureGround.Vertices(world, rules), byPrefab, island);
        if (byPrefab != null)
            Log.LogInfo($"  Staircases on the finished ground: pieces wholly under it, not placed: {dropped}; pieces the search left with nothing within reach to hold them: {StairLayout.SupportRefusals}" +
                (byPrefab.Count == 0 ? "" : " (" + string.Join(", ", byPrefab.Select(kv => $"{kv.Value} {kv.Key}")) + ")"));
    }

    /// <summary>
    /// The road from <paramref name="path"/>'s end at a location placed before its roads onto the location's
    /// landing, on its placed ground: a road where one gets there (<see cref="RoadLocationEntry"/>), else, in the Mountains
    /// or at a boss's entrance (<see cref="ApproachStairsAt"/>), a staircase (<see cref="RoadStairRuns.PlanPlacedLocationApproach"/>), carried on from the top row of the
    /// staircase the road ends on where it ends on one. False, with <paramref name="why"/>, where neither does.
    /// <paramref name="farGround"/>: the ground the road's other end was planned to meet (PlanFromPath).
    /// </summary>
    internal static bool PlanEntry(PlacedLocation placedLocation, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why,
        RoadRules rules, float? farGround = null) =>
        PlanEntry(placedLocation, atStart, path, plans, stairs, crossings, width, out road, out span, out why, out _, rules, farGround);

    /// <summary><see cref="PlanEntry(PlacedLocation, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, out RoadSpatialGrid.PlannedPath?, out RoadStairSpan?, out string, float?)"/>,
    /// and the landing the way was planned onto (<paramref name="arrival"/>, for the road's entry: EntranceArrivals.Laid reads it as
    /// the way is laid; null for a location without entrances). <paramref name="only"/>, <paramref name="entrances"/> and
    /// <paramref name="fallback"/>: one rung of the arrival ladder (<see cref="PlanArrival"/>): which ways, onto which targets.</summary>
    internal static bool PlanEntry(PlacedLocation placedLocation, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why,
        out EntranceArrivals.Arrival? arrival, RoadRules rules, float? farGround = null, EntryWays only = EntryWays.Both, bool entrances = true, bool fallback = true,
        EntryLayout? layout = null) =>
        PlanEntry(placedLocation, atStart, path, plans, stairs, crossings, width, out road, out span, out why, out arrival, out _, farGround, only, entrances, fallback, rules,
            layout: layout);

    /// <summary>The staircase laid out onto <paramref name="target"/> from one start of a road's end (<paramref name="request"/>),
    /// or null with <paramref name="why"/>: the entry's one layout step. Null where it is asked for, the real one
    /// (RoadStairRuns.PlanPlacedLocationApproach); a test hands its own to drive the starts and targets around it (the selection)
    /// without laying each one out.</summary>
    internal delegate RoadStairSpan? EntryLayout(LocationApproachRequest request, PlacedLocationShape target, out string why);

    /// <summary><see cref="PlanEntry(PlacedLocation, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, out RoadSpatialGrid.PlannedPath?, out RoadStairSpan?, out string, out EntranceArrivals.Arrival?, RoadRules, float?, EntryWays, bool, bool, EntryLayout?)"/>,
    /// and for the log every refusal met on the way (<paramref name="tried"/>: each target's, each start's along the road, its
    /// road's and its staircase's), the ways tried before the one taken where one was. Log only: the verdicts read
    /// <paramref name="why"/>.</summary>
    private static bool PlanEntry(PlacedLocation placedLocation, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why,
        out EntranceArrivals.Arrival? arrival, out string tried, float? farGround, EntryWays only, bool entrances, bool fallback, RoadRules rules, bool lastResort = false,
        EntryLayout? layout = null)
    {
        // Every rung, target and start of this arrival shares one set of support answers for its approaches (StretchAnswers.ForAnArrival).
        using RoadStairRuns.StretchAnswers.ArrivalScope sharedAnswers = RoadStairRuns.StretchAnswers.ForAnArrival();
        arrival = null;
        // Its targets in order (PlacedLocation.Targets): the entrance its road reaches best, nearest the road's end first (a Location
        // without entrances, its own landing), each tried as a whole (every start along the road, a road then a staircase); where
        // none is reached, its fallback (PlacedLocation.Fallback: its levelled ground as a whole, wherever it levels some) as a
        // second target, held to every rule as the first.
        Vector2 end = path[atStart ? 0 : path.Count - 1];
        bool hasEntrances = placedLocation.Entrances.Count > 0;
        IEnumerable<PlacedLocationShape> first = placedLocation.EntranceTargets.OrderBy(e => Vector2.Distance(e.Landing, end));
        PlacedLocationShape? second = !hasEntrances && ReferenceEquals(placedLocation.Fallback, placedLocation.Shape) ? null : placedLocation.Fallback;
        var refused = new List<string>();
        var said = new List<string>();
        foreach (PlacedLocationShape target in (entrances ? first : Enumerable.Empty<PlacedLocationShape>()).Concat(
            fallback && second != null ? new[] { second } : Array.Empty<PlacedLocationShape>()))
        {
            if (PlanEntryTo(placedLocation, target, atStart, path, plans, stairs, crossings, width, out road, out span, out string one, out string starts, farGround, rules, only, lastResort, layout))
            {
                if (starts != "") said.Add(EntranceArrivals.Name(target) + ": " + starts);
                tried = string.Join(" | ", said);
                if (hasEntrances) arrival = new EntranceArrivals.Arrival(target, tried);
                why = "";
                return true;
            }
            refused.Add(EntranceArrivals.Name(target) + ": " + one);
            said.Add(EntranceArrivals.Name(target) + ": " + starts);
        }
        road = null;
        span = null;
        why = string.Join(" | ", refused);
        tried = string.Join(" | ", said);
        EntranceArrivals.Failed(placedLocation, tried);
        return false;
    }

    /// <summary><see cref="PlanEntry"/> onto one landing of the location: <paramref name="target"/>, its shape for it.</summary>
    /// <param name="tried">For the log: each start's refusal (<see cref="StartsRefused"/>), the ways tried before the one taken
    /// where one was. <paramref name="why"/> stays the road's own end's refusal, which the ladder and the ring read.</param>
    private static bool PlanEntryTo(PlacedLocation placedLocation, PlacedLocationShape target, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why,
        out string tried, float? farGround, RoadRules rules, EntryWays only = EntryWays.Both, bool lastResort = false, EntryLayout? layout = null)
    {
        why = "";
        tried = "";
        // Each start's last refusal, for the log (StartsRefused).
        // The starts along the road: the cut-backs, then where the road enters the landing's reach (EntryStarts).
        float[] backs = EntryStarts(atStart, plans, target.Landing);
        var startWhy = new string?[backs.Length];
        long began = SearchStats.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        int tries = 0;
        try
        {
        // From the road's end, else from further back along its last stretch with the road cut there: the
        // way onto the landing then has more length to climb, and a staircase from there takes the road's
        // place instead of running beside it. From its end alone, 111 roads were refused at their
        // landings, "grade: ends too far apart for the cap" and "stairs: on its road" (5568,3904: 29 times).
        // The way onto the landing is part of the road: it may not cross another road nor run beside one at its height
        // either (MeetingRefusal), and is planned again (as a staircase where a road onto it fails, from further back) where
        // it does. A road that fails on its own is left to the road's own check, which names it. A staircase is held off the
        // road's own earlier stretch too (EntryMeetingRefusal): one that doubles back to end beside it at its height is
        // refused, and is laid from further back along the road, where the road is already at that height.
        bool checkMeeting = MeetingRefusal(plans, out _, rules) == null;
        // The road's own line is built once for every candidate from the same road (OwnRoadOf), when one is first asked.
        Func<RoadSpatialGrid.PlannedPath?, RoadStairSpan?, string?> MeetsFrom(List<RoadSpatialGrid.PlannedPath> withPlans, Vector2 end)
        {
            var own = new Lazy<OwnRoad?>(() => OwnRoadOf(withPlans, atStart), false);
            return (entryRoad, entryStairs) => EntryMeetingRefusal(atStart, withPlans, end, entryRoad, entryStairs, checkMeeting, rules, own);
        }
        // A start refused because the road to its foot is built as a ridge or a trench (RoadStairRuns.RidgeToFoot).
        bool ridged = false;
        // The arrival ladder's "level, then stairs": every start's road before any start's staircase, onto every target (a road onto
        // the entrance from further back beat a staircase at the road's end once the stair was allowed there, and staircases are
        // allowed onto every target in every biome, ApproachStairsAt). A start's road refused on the roads' pass is not planned again
        // on the staircases' (its refusal kept).
        var roadRefused = new string?[backs.Length];
        // One rung of the arrival ladder (PlanArrival) tries only its own ways (only).
        foreach (EntryWays ways in new[] { EntryWays.Road, EntryWays.Stairs }.Select(w => w & only).Where(w => w != 0))
        for (int b = 0; b < backs.Length; b++)
        {
            float back = backs[b];
            // Where the road enters the reach a road alone is tried: a staircase from there took the Location's staircase layouts
            // (EntryStairsPerLocation) before the start that laid it on the base (MountainCave02s lost their staircases).
            if (ways == EntryWays.Stairs && b >= EntryCutBacks.Length) continue;
            List<Vector2> p = path;
            RoadSpatialGrid.PlannedPath piece = atStart ? plans[0] : plans[plans.Count - 1];
            int shift = 0;
            if (back > 0f && !CutBack(atStart, back, path, piece, stairs, crossings, out p, out piece, out shift)) break;
            var cutPlans = new List<RoadSpatialGrid.PlannedPath>(plans);
            cutPlans[atStart ? 0 : plans.Count - 1] = piece;
            tries++;
            // A staircase from here leaves the road as it is planned to here. Its end planned again to its ground may clear a
            // ridge or a trench (ridged, below).
            if (ways == EntryWays.Stairs && ShapeRefusedFirst(cutPlans, crossings, stairs, rules) is Refusal shaped)
            {
                string whyShaped = shaped.Reason;
                if (shaped.Reason is RidgeRoadRefusal or TrenchRoadRefusal)
                {
                    ridged = true;
                    // Said as the road to the staircase's foot where the ridge or trench is there (EntryRidge).
                    if (RoadEnd(atStart, p, cutPlans, stairs, crossings, shift) is var (_, _, onStairs) && EntryRidge(cutPlans, atStart, onStairs, rules) is { } toFoot)
                    {
                        System.Threading.Interlocked.Increment(ref RoadStairRuns.RidgesToFeet);
                        whyShaped = RoadStairRuns.RidgeRefusal(toFoot);
                    }
                }
                startWhy[b] = whyShaped;
                if (back == 0f) why = whyShaped;
                continue;
            }
            if (!PlanEntryFrom(placedLocation, target, atStart, p, cutPlans, stairs, crossings, width, shift, MeetsFrom, farGround, out road, out span, out string whyHere,
                    out WayInPlan? wayIn, rules, ways, roadRefused[b], lastResort, layout))
            {
                if (ways == EntryWays.Road) roadRefused[b] = whyHere;
                startWhy[b] = whyHere;
                if (back == 0f) why = whyHere;
                ridged |= whyHere.Contains(RoadStairRuns.RidgeToFootRefusal);
                continue;
            }
            // A road onto the landing is the road's own last stretch: the road as it was planned with it (from this start, its
            // cut taken with it) replaces it.
            if (wayIn != null)
            {
                wayIn.Apply(path, plans, stairs, crossings);
                if (back > 0f && RoadsLog) m_locationApproaches.AddOrUpdate(StartTally(b, back), 1, (_, c) => c + 1);
            }
            else if (back > 0f)
            {
                ApplyCutBack(atStart, path, p, plans, piece, stairs, crossings, shift);
                if (RoadsLog) m_locationApproaches.AddOrUpdate(StartTally(b, back), 1, (_, c) => c + 1);
            }
            tried = StartsRefused(startWhy, backs);
            if (RoadsLog && b >= EntryCutBacks.Length)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                    $"[WAYIN] from where the road enters the reach: {placedLocation.Record.Prefab} at ({placedLocation.Centre.x:F0}, {placedLocation.Centre.y:F0}) reached by {(wayIn != null ? "road" : "staircase")} from {back:F1} m back; refused before: {tried}"));
            why = "";
            return true;
        }
        // The road to the staircase's end built as a ridge or a trench: the staircase starts from where the road meets it on
        // its ground (its foot for a landing above, its top for one below; the end itself where it does already), the road's
        // heights planned again to meet the ground there (EntryFromItsGround), as a road staircase's ends are moved
        // (RoadStairRuns.StartLower, RoadStairRuns.EndHigher: RoadStairRuns.MoveToItsGround, the one end mover).
        if (ridged)
        {
            tries++;
            string onItsGround = EntryFromItsGround(placedLocation, target, atStart, path, plans, stairs, crossings, width, farGround, MeetsFrom, out road, out span, rules, layout);
            tried = StartsRefused(startWhy, backs);
            if (onItsGround == "") { why = ""; return true; }
            why += "; from its ground: " + onItsGround;
            tried += "; from its ground: " + onItsGround;
        }
        else tried = StartsRefused(startWhy, backs);
        road = null;
        span = null;
        why += FormattableString.Invariant($" (also from up to {backs[backs.Length - 1]:F0} m back along the road)");
        return false;
        }
        finally { if (SearchStats.Enabled) SearchStats.Record(SearchStats.LandingEntry, why == "", false, tries, began); }
    }

    /// <summary>
    /// The way onto a placed location's landing from where its road meets the staircase on its own ground, where the road to
    /// its end is built as a ridge or a trench (RoadStairRuns.RidgeToFoot): the one end mover's move of the road's end
    /// (<see cref="FromItsGround(Vector2, string, float?, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, float?, Func{Vector2, float}, LayFromItsGround, bool, string?)"/>,
    /// on the ground before roads), the landing's height (<see cref="ArrivalHeight"/>) choosing which end of the staircase is
    /// moved first, and the way onto the landing laid from there (<see cref="PlanEntryFrom"/>): a road onto it taken as its
    /// road's last stretch (WayInPlan), else the road as planned again to its ground there. The new end meets its own ground,
    /// not a target: a target holds the end ramp toward it for its whole length (RoadEndpointRamp.BaseHeight), a level shelf
    /// on fill down the slope to a landing above, a cut into the rim above a landing below.
    /// </summary>
    private static string EntryFromItsGround(PlacedLocation placedLocation, PlacedLocationShape target, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, float? farGround,
        Func<List<RoadSpatialGrid.PlannedPath>, Vector2, Func<RoadSpatialGrid.PlannedPath?, RoadStairSpan?, string?>> meetsFrom,
        out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, RoadRules rules, EntryLayout? layout = null)
    {
        RoadSpatialGrid.PlannedPath? laidRoad = null;
        RoadStairSpan? laidSpan = null;
        string Lay(List<Vector2> lowPath, List<RoadSpatialGrid.PlannedPath> lowPlans, List<RoadCrossing> lowCrossings, int shift, out Action? apply)
        {
            apply = null;
            if (!PlanEntryFrom(placedLocation, target, atStart, lowPath, lowPlans, stairs, lowCrossings, width, shift, meetsFrom, farGround, out laidRoad, out laidSpan, out string why,
                    out WayInPlan? wayIn, rules, layout: layout))
                return why;
            if (wayIn != null) apply = () => wayIn.Apply(path, plans, stairs, crossings);
            return "";
        }
        Vector2 roadEnd = path[atStart ? 0 : path.Count - 1];
        string refused = FromItsGround(placedLocation.Centre, placedLocation.Record.Prefab, ArrivalHeight(placedLocation.Centre, 0f, roadEnd), atStart, path, plans,
            stairs, crossings, width, farGround, GroundBeforeRoads(GenerationWorld), Lay, tally: true,
            RoadsLog ? "placed first: onto its landing from its ground along its road" : null, rules);
        (road, span) = refused == "" ? (laidRoad, laidSpan) : (null, null);
        return refused;
    }

    /// <summary>Lays the way onto a Location from the road's end moved to its ground (<see cref="FromItsGround(Vector2, string, float?, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, float?, Func{Vector2, float}, LayFromItsGround, bool, string?)"/>):
    /// the road planned again to that end (<paramref name="lowPath"/>, <paramref name="lowPlans"/>, <paramref name="lowCrossings"/>;
    /// the staircases' indices are <paramref name="shift"/> more than on it). "" where laid, else why not. <paramref name="apply"/>:
    /// how the road is taken where it is not simply the road as planned again (a road onto a landing taken as its last stretch).</summary>
    private delegate string LayFromItsGround(List<Vector2> lowPath, List<RoadSpatialGrid.PlannedPath> lowPlans, List<RoadCrossing> lowCrossings, int shift, out Action? apply);

    /// <summary>
    /// A staircase onto the Location at <paramref name="centre"/> from where its road meets the staircase on its own ground
    /// (<paramref name="ground"/>), where the road to its end is built as a ridge or a trench (RoadStairRuns.RidgeToFoot): the
    /// road's end moved back along it to the nearest point that meets the staircase's end there on its ground
    /// (RoadStairRuns.EndOnItsGround, the one end mover, within <see cref="PlacedLocationReach"/>; the end itself where it does
    /// already), the staircase's top first where the Location's level (<paramref name="landing"/>) stands under the road's end,
    /// else its foot (<see cref="EntrySides"/>), the road planned again to meet its ground there (its other end to meet
    /// <paramref name="farGround"/>, as it was planned), and the staircase laid from there (<paramref name="lay"/>); taken (the
    /// path, its plans, and the staircases' and crossings' indices moved with it) where it is, its road within the earthwork cap
    /// and held to no ridge. Why not, else "". Asked onto a Location placed first (<see cref="PlanEntry"/>),
    /// a Location made ready from its predicted ground included (PlacedLocations.Predicted): one mover for all.
    /// <paramref name="label"/> names the Location in the log; <paramref name="tally"/> counts a move
    /// (RoadStairRuns.FeetStartedLower), <paramref name="tallyAs"/> says it among the approach counts.
    /// </summary>
    private static string FromItsGround(Vector2 centre, string label, float? landing, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, float? farGround, Func<Vector2, float> ground, LayFromItsGround lay,
        bool tally, string? tallyAs, RoadRules rules)
    {
        // The structure nearest the end: the road is not cut back past it.
        int structures = -1;
        foreach (RoadStairSpan s in stairs) structures = atStart ? (structures < 0 ? s.FromIndex : Mathf.Min(structures, s.FromIndex)) : Mathf.Max(structures, s.ToIndex);
        foreach (RoadCrossing c in crossings) structures = atStart ? (structures < 0 ? c.FromIndex : Mathf.Min(structures, c.FromIndex)) : Mathf.Max(structures, c.ToIndex);
        // The staircase's end at the road: its top where it goes down onto a landing under the road's end, else its foot; and
        // where that end's move lays nothing, the other end's (a road over a hump to its end: its foot lower down the road,
        // under the landing, the staircase climbing onto it).
        Vector2 roadEnd = path[atStart ? 0 : path.Count - 1];
        var said = new List<string>();
        foreach (var which in EntrySides(landing, ground(roadEnd)))
        {
            string one = FromItsGround(centre, label, landing, atStart, path, plans, stairs, crossings, width, farGround, structures, ground, roadEnd,
                which, lay, tally, tallyAs, rules);
            if (one == "") return "";
            said.Add((which == RoadStairRuns.StairEndKind.Top ? "its top: " : "its foot: ") + one);
        }
        return string.Join("; ", said);
    }

    /// <summary>The order the ends of a staircase onto a Location are moved to its road's ground in
    /// (<see cref="FromItsGround(Vector2, string, float?, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, float?, Func{Vector2, float}, LayFromItsGround, bool, string?)"/>):
    /// its top first where the landing (<paramref name="landing"/>, <see cref="ArrivalHeight"/>; a Location placed after its
    /// roads: its level, LocationLevelling.CentreHeight) stands under the road's end's ground (<paramref name="endGround"/>), the
    /// staircase going down from the road; else its foot first; then the other end (a road over a hump to its end, a landing just
    /// under it: its foot lower down the road, under the landing, the staircase climbing onto it). An unknown landing: the foot first.</summary>
    internal static RoadStairRuns.StairEndKind[] EntrySides(float? landing, float endGround) =>
        landing is float l && l < endGround
            ? new[] { RoadStairRuns.StairEndKind.Top, RoadStairRuns.StairEndKind.Foot }
            : new[] { RoadStairRuns.StairEndKind.Foot, RoadStairRuns.StairEndKind.Top };

    /// <summary><see cref="FromItsGround(Vector2, string, float?, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, float?, Func{Vector2, float}, LayFromItsGround, bool, string?)"/>
    /// with the staircase's <paramref name="which"/> end at the road.</summary>
    private static string FromItsGround(Vector2 centre, string label, float? landing, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, float? farGround,
        int structures, Func<Vector2, float> ground, Vector2 roadEnd, RoadStairRuns.StairEndKind which, LayFromItsGround lay, bool tally, string? tallyAs, RoadRules rules)
    {
        long began = RoadsLog ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        void Shift(int by) { foreach (RoadStairSpan s in stairs) { s.FromIndex -= by; s.ToIndex -= by; } foreach (RoadCrossing c in crossings) { c.FromIndex -= by; c.ToIndex -= by; } }
        // The road planned again to a candidate end at path[at], to meet its own ground there (its other end to meet farGround, as
        // it was planned), and why it would be refused as a start for the staircase, or null: not planned, past the earthwork cap
        // or held on a ridge, or built as a ridge or a trench to the staircase's end (EntryRidge on the same ground, the
        // refusal's own test). The end mover takes a point only where it is not refused (RoadStairRuns.EndOnItsGround's built: one
        // judge for the move and the refusal; its approach, ApproachUnder/Over, the cheap pre-filter).
        var planned = new Dictionary<int, (List<Vector2> path, List<RoadSpatialGrid.PlannedPath>? plans, List<RoadCrossing> crossings, string? refused)>();
        int judged = 0, nearestRefused = -1;
        bool Built(int at)
        {
            var atPath = atStart ? path.GetRange(at, path.Count - at) : path.GetRange(0, at + 1);
            int by = atStart ? at : 0;
            var atCrossings = new List<RoadCrossing>(crossings);
            Shift(by);
            List<RoadSpatialGrid.PlannedPath>? atPlans = PlanRoadPathWithCrossings(atPath, atCrossings, width, rules,
                atStart ? null : farGround, atStart ? farGround : null, stairs,
                locations: new RoadLocationProtection.Targets(atStart ? centre : null, atStart ? null : centre));
            Shift(-by);
            string? refused = null;
            var none = new List<Vector2>();
            if (atPlans == null) refused = "the road to it not planned: " + (RoadSpatialGrid.LastRefusal ?? "refused");
            else if (PastTerrainLimit(atPlans, rules.EarthworkLimit, none) > 0 || HeldRidges(atPlans, none) > 0) refused = "the road to it past the earthwork cap or held on a ridge";
            else if (ShapeRefusedFirst(atPlans, atCrossings, Array.Empty<RoadStairSpan>(), rules) is Refusal shaped) refused = "the road to it " + shaped.Reason;
            else if (RoadEnd(atStart, atPath, atPlans, stairs, atCrossings, by) is not var (_, _, onStairs)) refused = "no road at the end";
            else if (EntryRidge(atPlans, atStart, onStairs, rules, ground) is { } ridge) refused = RoadStairRuns.RidgeRefusal(ridge);
            planned[at] = (atPath, atPlans, atCrossings, refused);
            judged++;
            if (refused != null && nearestRefused < 0) nearestRefused = at;
            return refused == null;
        }
        int endAt = atStart ? 0 : path.Count - 1;
        int j = RoadStairRuns.EndOnItsGround(path, atStart, structures, ground, PlacedLocationReach, which, rules, Built);
        if (j < 0)
        {
            string nothing = "no point back along the road where it meets its ground";
            if (nearestRefused >= 0)
                nothing += FormattableString.Invariant(
                    $" as its road is built ({judged} tried; nearest {RoadStairRuns.Along(path, nearestRefused, endAt):F0} m back at ({path[nearestRefused].x:F1}, {path[nearestRefused].y:F1}): {planned[nearestRefused].refused})");
            return nothing;
        }
        var (lowPath, lowPlans, lowCrossings, _) = planned[j];
        int shift = atStart ? j : 0;
        string? said = null;
        if (RoadsLog)
        {
            // Log only: the end the staircase is laid from, before and after the road is planned again to its ground there, what
            // came of it and what it cost (the roads planned again to judge the points tried, and the way onto the landing).
            RoadSpatialGrid.PlannedPath was = atStart ? plans[0] : plans[plans.Count - 1];
            float wasEnd = atStart ? was.Heights[0] : was.Heights[was.Heights.Count - 1];
            string now = lowPlans == null ? "not planned" : FormattableString.Invariant(
                $"{(atStart ? lowPlans[0].Heights[0] : lowPlans[lowPlans.Count - 1].Heights[lowPlans[lowPlans.Count - 1].Heights.Count - 1]):F1}");
            said = FormattableString.Invariant(
                $"[WAYIN] from its ground: {label} at ({centre.x:F1}, {centre.y:F1}), its {which} (landing {landing:F1}): road end ({roadEnd.x:F1}, {roadEnd.y:F1}) ground {ground(roadEnd):F1} planned {wasEnd:F1}; {(j == endAt ? "the end itself" : FormattableString.Invariant($"moved {RoadStairRuns.Along(path, j, endAt):F0} m to ({path[j].x:F1}, {path[j].y:F1}) ground {ground(path[j]):F1}"))}, planned again {now} ({judged} judged as built)");
        }
        string Done(string verdict)
        {
            if (said != null)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(said + FormattableString.Invariant(
                    $": {(verdict == "" ? "laid" : verdict)} ({(System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms)"));
            return verdict;
        }
        // Judged as built (Built): planned, within the earthwork cap, held to no ridge, and no ridge or trench to the staircase.
        if (lowPlans == null) return Done("the road to it not planned: " + (RoadSpatialGrid.LastRefusal ?? "refused"));
        string why = lay(lowPath, lowPlans, lowCrossings, shift, out Action? apply);
        if (why != "") return Done(why);
        if (apply != null) apply();
        else
        {
            path.Clear(); path.AddRange(lowPath);
            plans.Clear(); plans.AddRange(lowPlans);
            Shift(shift);
            crossings.Clear(); crossings.AddRange(lowCrossings);
        }
        if (tally) System.Threading.Interlocked.Increment(ref RoadStairRuns.FeetStartedLower);
        if (tallyAs != null) m_locationApproaches.AddOrUpdate(tallyAs + (which == RoadStairRuns.StairEndKind.Top
            ? ", its top on its ground" : ", its foot on its ground"), 1, (_, c) => c + 1);
        return Done("");
    }

    /// <summary>The road's planned pieces with the way onto a placed location's landing (a road, or a staircase's walked pieces)
    /// on its end at the location, running from <paramref name="end"/>, the road's end, onto the landing: the road as it meets the
    /// network (<see cref="MeetingRefusal"/>).</summary>
    internal static List<RoadSpatialGrid.PlannedPath> WithEntry(bool atStart, List<RoadSpatialGrid.PlannedPath> plans, Vector2 end,
        RoadSpatialGrid.PlannedPath? road, RoadStairSpan? span)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        if (road != null) { points.AddRange(road.Points); heights.AddRange(road.Heights); }
        else if (span != null)
        {
            // Its walk: the pieces are laid a row at a time, side by side across the width, so each row (consecutive
            // walked pieces at one height) is one point at its middle, on its walking surface (RoadStairRuns.Surface).
            var row = new List<StructurePiece>();
            void EndRow()
            {
                if (row.Count == 0) return;
                points.Add(new Vector2(row.Average(q => q.Position.x), row.Average(q => q.Position.z)));
                heights.Add(RoadStairRuns.Surface(row[0]));
                row.Clear();
            }
            foreach (StructurePiece piece in StairRun.FromPlan(span.FromPoint, span.ToPoint, RoadStairRuns.WidthOf(span.Plan), span.Plan).Pieces)
            {
                if (piece.Kind != StructurePieceKind.StairStep && piece.Kind != StructurePieceKind.StairFloor) continue;
                if (row.Count > 0 && (FloatBits.Abs(piece.Position.y - row[0].Position.y) > 0.05f || piece.Kind != row[0].Kind
                    || Vector2.Distance(new Vector2(piece.Position.x, piece.Position.z), new Vector2(row[0].Position.x, row[0].Position.z)) > RoadStairRuns.WidthOf(span.Plan) + 0.5f))
                    EndRow();
                row.Add(piece);
            }
            EndRow();
        }
        var all = new List<RoadSpatialGrid.PlannedPath>(plans);
        if (points.Count == 0) return all;
        // From the road's end onto the landing; before the road where the road starts at the location.
        if ((points[0] - end).sqrMagnitude > (points[points.Count - 1] - end).sqrMagnitude) { points.Reverse(); heights.Reverse(); }
        if (atStart) { points.Reverse(); heights.Reverse(); }
        var entry = new RoadSpatialGrid.PlannedPath(points, heights, points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 0f, false);
        if (atStart) all.Insert(0, entry); else all.Add(entry);
        return all;
    }

    /// <summary>How far back along a road's last stretch the way onto a placed location's landing may start,
    /// the road cut there, tried in turn (<see cref="PlanEntry"/>); the first is the road's own end.</summary>
    internal static readonly float[] EntryCutBacks = { 0f, 12f, 24f };

    /// <summary>The starts along a road's last stretch a way onto <paramref name="landing"/> is tried from, in turn: the cut-backs
    /// (<see cref="EntryCutBacks"/>), then where the road enters the landing's reach (<see cref="ReachEntryBack"/>), where that
    /// lies further back than the last cut-back.</summary>
    internal static float[] EntryStarts(bool atStart, List<RoadSpatialGrid.PlannedPath> plans, Vector2 landing)
    {
        float reach = ReachEntryBack(atStart ? plans[0] : plans[plans.Count - 1], atStart, landing);
        return reach > EntryCutBacks[EntryCutBacks.Length - 1] ? EntryCutBacks.Append(reach).ToArray() : EntryCutBacks;
    }

    /// <summary>How far back along <paramref name="piece"/> from its end at the Location (<paramref name="atStart"/>) the road
    /// enters the landing's reach: its points walked in from that end while they stand within <see cref="PlacedLocationReach"/>
    /// of <paramref name="landing"/>, the length to the last of them.</summary>
    internal static float ReachEntryBack(RoadSpatialGrid.PlannedPath piece, bool atStart, Vector2 landing)
    {
        int n = piece.Points.Count;
        float walked = 0f, back = 0f;
        for (int i = 1; i < n; i++)
        {
            int a = atStart ? i - 1 : n - i, b = atStart ? i : n - 1 - i;
            walked += Vector2.Distance(piece.Points[a], piece.Points[b]);
            if (Vector2.Distance(piece.Points[b], landing) > PlacedLocationReach) break;
            back = walked;
        }
        return back;
    }

    /// <summary>For the summary: the start a way onto a placed location's landing was taken from, a cut-back by its length, the
    /// reach's entry as one.</summary>
    private static string StartTally(int b, float back) => b >= EntryCutBacks.Length
        ? "placed first: onto its landing from where its road enters the reach"
        : FormattableString.Invariant($"placed first: onto its landing from {back:F0} m back along its road");

    /// <summary>For the log: each start's refusal along the road (<paramref name="backs"/>, its last way tried there), the
    /// starts not tried left out.</summary>
    private static string StartsRefused(string?[] startWhy, float[] backs)
    {
        var said = new List<string>();
        for (int b = 0; b < startWhy.Length; b++)
            if (startWhy[b] is string one)
                said.Add(backs[b] > 0f ? FormattableString.Invariant($"from {backs[b]:F0} m back{(b >= EntryCutBacks.Length ? " (where it enters the reach)" : "")}: {one}") : "from its end: " + one);
        return string.Join(" / ", said);
    }

    /// <summary>Which ways onto a placed location's landing one start tries (<see cref="PlanEntryFrom"/>, in
    /// <see cref="PlanEntryTo"/>'s order): a road, a staircase, or a road then a staircase.</summary>
    [Flags]
    internal enum EntryWays { Road = 1, Stairs = 2, Both = Road | Stairs }

    /// <summary>The stair layout's allowance for a way onto a placed location's landing, per landing and start
    /// tried: a road's staircase's (<see cref="RoadStairRuns.GenerationTotalExpansions"/>).</summary>
    internal static int EntryTotalExpansions => RoadRules.Ambient.EntryTotalExpansions;
    /// <summary>Its stall, as set (RoadRules.EntryStall).</summary>
    internal static int EntryStall => RoadRules.Ambient.EntryStall;

    /// <summary>Starts within a cell of this size (and a metre of height) lay the same staircase onto a landing.</summary>
    private const float EntryStartCell = 2f;
    /// <summary>How many starts' staircases onto one placed location's landing are laid out before no more are. As set (RoadRules, the config's; tests vary it).</summary>
    internal static int EntryStairsPerLocation => RoadRules.Ambient.EntryStairsPerLocation;
    /// <summary>Staircases onto placed locations' landings laid out this generation (tests).</summary>
    internal static int EntryStairLayouts;
    /// <summary>How many starts' staircases onto each placed location's landing could not be laid (<see cref="EntryStairsPerLocation"/>
    /// spent), by location: the entrance staircase budget. Like <see cref="m_entryStairsFailed"/> it is the island's own (only the
    /// island worker that owns the location reads and writes it), so it is kept as every other share of a staged island is
    /// (StagedMap): apart while the island is hidden, in its checkpoint (IslandImage: a resumed island spends the budget its build
    /// had spent, never a fresh one), forgotten with its attempt (<see cref="ForgetNetworkOn"/>: its next attempt from its start
    /// spends a fresh one, as a build of it alone does), folded at its show (<see cref="FoldStagedEntryStairs"/>). With nothing
    /// hidden (every run but a staged one) it is the published map alone, written as it always was.</summary>
    private static readonly StagedMap<((float, float) location, int entrance), int> m_entryStairsTried = new();
    /// <summary>Staircases onto placed locations' landings that could not be laid, by location, start and height, and why:
    /// read and written by the island worker that owns the location; kept as <see cref="m_entryStairsTried"/> is.</summary>
    private static readonly StagedMap<(((float, float) location, int entrance) target, int x, int z, int h, bool onTop), string> m_entryStairsFailed = new();

    /// <summary>The staircase from the start <paramref name="key"/> names onto its landing could not be laid, for
    /// <paramref name="why"/>: not laid out again from that start, and one more of the landing's
    /// <see cref="EntryStairsPerLocation"/> starts spent (<paramref name="triedBefore"/> spent before it).</summary>
    private static void EntryStairsNotLaid((((float, float) location, int entrance) target, int x, int z, int h, bool onTop) key, string why, int triedBefore)
    {
        m_entryStairsFailed.Set(key, why);
        m_entryStairsTried.Set(key.target, triedBefore + 1);
    }

    /// <summary>Hidden island <paramref name="tag"/>'s entrance staircase memo and budget (<see cref="m_entryStairsFailed"/>,
    /// <see cref="m_entryStairsTried"/>), for its checkpoint (IslandImage, <see cref="WriteIslandRecords"/>) and the line its show
    /// logs: each key it wrote, in key order.</summary>
    private static void WriteEntryStairs(System.IO.BinaryWriter w, int tag)
    {
        m_entryStairsTried.WriteStaged(tag, w, Comparer<((float, float) location, int entrance)>.Default.Compare, WriteEntrance, (bw, v) => bw.Write(v));
        m_entryStairsFailed.WriteStaged(tag, w, Comparer<(((float, float) location, int entrance) target, int x, int z, int h, bool onTop)>.Default.Compare,
            (bw, k) => { WriteEntrance(bw, k.target); bw.Write(k.x); bw.Write(k.z); bw.Write(k.h); bw.Write(k.onTop); }, (bw, v) => bw.Write(v));
    }

    /// <summary>Hidden island <paramref name="tag"/>'s entrance staircase memo and budget read back (<see cref="WriteEntryStairs"/>)
    /// where it has none: on the island's thread (IslandImage.Restore, <see cref="ReadIslandRecords"/>).</summary>
    private static void ReadEntryStairs(System.IO.BinaryReader r, int tag)
    {
        m_entryStairsTried.ReadStaged(tag, r, 13, ReadEntrance, br => br.ReadInt32());
        m_entryStairsFailed.ReadStaged(tag, r, 26, br => (ReadEntrance(br), br.ReadInt32(), br.ReadInt32(), br.ReadInt32(), br.ReadBoolean()), br => br.ReadString());
    }

    private static void WriteEntrance(System.IO.BinaryWriter w, ((float, float) location, int entrance) e) { w.Write(e.location.Item1); w.Write(e.location.Item2); w.Write(e.entrance); }
    private static ((float, float) location, int entrance) ReadEntrance(System.IO.BinaryReader r) => ((r.ReadSingle(), r.ReadSingle()), r.ReadInt32());

    /// <summary>Hidden island <paramref name="tag"/>'s entrance staircase memo and budget join the published ones at its show
    /// (PublishStagedIsland, main thread), said once with a digest of what it held (its starts not laid out again, its landings
    /// with starts spent): two builds of an island, one resumed from its checkpoint, publish the same digest when they spent the
    /// same budget.</summary>
    internal static void FoldStagedEntryStairs(int tag)
    {
        int failed = m_entryStairsFailed.StagedCount(tag), tried = m_entryStairsTried.StagedCount(tag);
        long digest;
        using (var stream = new System.IO.MemoryStream())
        {
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) WriteEntryStairs(w, tag);
            digest = CheckpointCodec.Fnv(stream.ToArray(), (int)stream.Length);
        }
        m_entryStairsTried.Fold(tag);
        m_entryStairsFailed.Fold(tag);
        Log.LogDebug(FormattableString.Invariant($"Staged island {tag}: {failed} entrance staircase start(s) not laid out again, {tried} landing(s) with starts spent (entrance memo {digest:x16})"));
    }

#if ROADS_TESTS
    /// <summary>A staircase onto a landing noted as not laid from a start, as a generation's search notes it (tests).</summary>
    internal static void EntryStairsNotLaidForTests((((float, float) location, int entrance) target, int x, int z, int h, bool onTop) key, string why)
    {
        m_entryStairsTried.TryGetValue(key.target, out int tried);
        EntryStairsNotLaid(key, why, tried);
    }

    /// <summary>What this thread's island reads of the memo for a start (tests): why its staircase is not laid out again (null:
    /// it may be), and how many of its landing's starts were spent.</summary>
    internal static (string? failed, int tried) EntryStairsMemoForTests((((float, float) location, int entrance) target, int x, int z, int h, bool onTop) key) =>
        (m_entryStairsFailed.TryGetValue(key, out string? why) ? why : null, m_entryStairsTried.TryGetValue(key.target, out int tried) ? tried : 0);
#endif

    /// <summary>How far from where a road ends a placed location's landing may be for the road to be carried on
    /// onto it: from the ring round a Dvergr entrance (41 m out, its landing 24 m) anywhere but its back. A
    /// landing facing the sea is reached along the shore from the side or behind (at -6016,4736: water
    /// 6-14 m out to the N, NE, E and SE of its landing, dry ground only to the S, SW and W). The one reach: every reach rule measures from a landing at it (<see cref="PlacedLocation.WithinReach"/>).</summary>
    public const float PlacedLocationReach = 64f;

    /// <summary>
    /// The road with its end at a location pulled <paramref name="back"/> metres back along its last planned
    /// stretch: that stretch cut at the planned point there, and the waypoints past it replaced by it.
    /// False where the stretch is too short, or a staircase or a river crossing lies in the part cut away.
    /// <paramref name="shift"/> is how many waypoints the start lost: everything indexed along the path (its
    /// staircases and its crossings) moves down by it when the cut is taken (<see cref="ApplyCutBack"/>). The
    /// one owner of cutting a road back: the crossings' indices were not moved with the staircases', and the
    /// network hints then read stale crossing ranges (a hint on a bridge or ford waypoint).
    /// </summary>
    internal static bool CutBack(bool atStart, float back, List<Vector2> path, RoadSpatialGrid.PlannedPath piece,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, out List<Vector2> cutPath, out RoadSpatialGrid.PlannedPath cutPiece, out int shift)
    {
        cutPath = path;
        cutPiece = piece;
        shift = 0;
        int n = piece.Points.Count;
        if (n < 3 || path.Count < 2) return false;
        // The planned point `back` metres in from the location's end, leaving at least a few metres of stretch.
        int k = -1;
        float walked = 0f;
        for (int i = 1; i < n - 1; i++)
        {
            int a = atStart ? i - 1 : n - i, b2 = atStart ? i : n - 1 - i;
            walked += Vector2.Distance(piece.Points[a], piece.Points[b2]);
            if (walked >= back) { k = b2; break; }
        }
        if (k < 0) return false;
        int from = atStart ? k : 0, count = atStart ? n - k : k + 1;
        float rest = 0f;
        for (int i = from + 1; i < from + count; i++) rest += Vector2.Distance(piece.Points[i - 1], piece.Points[i]);
        if (rest < 4f) return false;
        Vector2 cut = piece.Points[k];
        // The waypoints within `back` of the location's end go; the cut point takes their location.
        int drop = 0;
        float along = 0f;
        for (int i = 1; i < path.Count - 1; i++)
        {
            int a = atStart ? i - 1 : path.Count - i, b2 = atStart ? i : path.Count - 1 - i;
            along += Vector2.Distance(path[a], path[b2]);
            if (along >= back) break;
            drop = i;
        }
        int dropped = drop + 1;
        foreach (RoadStairSpan s in stairs)
            if (atStart ? s.FromIndex < dropped : s.ToIndex > path.Count - 1 - dropped) return false;
        foreach (RoadCrossing c in crossings)
            if (atStart ? c.FromIndex < dropped : c.ToIndex > path.Count - 1 - dropped) return false;
        var trimmed = atStart ? path.GetRange(dropped, path.Count - dropped) : path.GetRange(0, path.Count - dropped);
        if (atStart) trimmed.Insert(0, cut); else trimmed.Add(cut);
        if (trimmed.Count < 2) return false;
        shift = atStart ? dropped - 1 : 0;
        var points = piece.Points.GetRange(from, count);
        cutPiece = new RoadSpatialGrid.PlannedPath(points, piece.Heights.GetRange(from, count), piece.DebugInfos.Count == piece.Points.Count ? piece.DebugInfos.GetRange(from, count) : new List<RoadPointDebugInfo>(piece.DebugInfos),
            piece.Width, rest, piece.FollowTerrain)
        {
            Widths = piece.Widths?.GetRange(from, count),
            Junctions = RoadSpatialGrid.Junction.On(piece.Junctions, at => points.Exists(q => (q - at).sqrMagnitude <= 1f)),
            Unpainted = piece.Unpainted?.GetRange(from, count),
            Grades = piece.Range(piece.Grades, from, count), Held = piece.Range(piece.Held, from, count),
            // The cut end is no longer the one planned: only the other keeps its landing, and the staircase planned to meet
            // it there (RoadSpatialGrid.PlannedPath.StairAtStart, StairAtEnd: the road that meets that staircase's end).
            Landed = (!atStart && piece.Landed.start, atStart && piece.Landed.end),
            StairAtStart = atStart ? null : piece.StairAtStart, StairAtEnd = atStart ? piece.StairAtEnd : null,
            CrossingAtStart = atStart ? null : piece.CrossingAtStart, CrossingAtEnd = atStart ? piece.CrossingAtEnd : null,
            Locations = piece.Locations,
        };
        cutPath = trimmed;
        return true;
    }

    /// <summary>
    /// Where a road ends at one of its ends, and at what height: its last road point, or, where its last stretch is a
    /// staircase, that staircase's end (an approach or an entry carries on from there), or, where its last stretch is one of its
    /// <paramref name="crossings"/> run to its end (a wade or a raised ford out to its end at a Location's ring, the piece before it
    /// too short to plan or the ford its own structure), its end on that crossing at the height the crossing meets it there
    /// (its end's, StructureEnds, else the ground before roads): the crossing a way onto the landing finds again with its way
    /// (PlanWayIn's tail), and the end a ring's verdicts judge. Null where none is at the end. In game two SunkenCrypt4s'
    /// roads ended on a raised ford to their ring end and one offline on a wade 2.3 m in from it: "no road at the end", no way
    /// in tried, and no ring verdict asked. <paramref name="shift"/>: how many path points were cut back from the start since the
    /// staircases and crossings were indexed.
    /// </summary>
    private static (Vector2 end, float height, RoadStairSpan? onStairs)? RoadEnd(bool atStart, List<Vector2> path,
        List<RoadSpatialGrid.PlannedPath> plans, List<RoadStairSpan> stairs, List<RoadCrossing> crossings, int shift = 0)
    {
        Vector2 end = path[atStart ? 0 : path.Count - 1];
        if (plans.Count > 0)
        {
            RoadSpatialGrid.PlannedPath piece = atStart ? plans[0] : plans[plans.Count - 1];
            int at = atStart ? 0 : piece.Points.Count - 1;
            if (piece.Points.Count > 0 && Vector2.Distance(piece.Points[at], end) <= 0.5f) return (end, piece.Heights[at], null);
        }
        RoadStairSpan? onStairs = stairs.Find(s => atStart ? s.FromIndex - shift == 0 : s.ToIndex == path.Count - 1);
        if (onStairs != null) return atStart ? (onStairs.FromPoint, onStairs.FromHeight, onStairs) : (onStairs.ToPoint, onStairs.ToHeight, onStairs);
        RoadCrossing? onto = crossings.Find(c => atStart ? c.FromIndex - shift <= 0 : c.ToIndex - shift >= path.Count - 1);
        if (onto == null || GenerationWorld is not WorldGenerator world) return null;
        StructureEnds.End? met = atStart ? onto.FromEnd : onto.ToEnd;
        return (end, met?.Height ?? GroundBeforeRoads(end.x, end.y, world), null);
    }

    /// <summary>Take a cut made by <see cref="CutBack"/>: the path and its end piece replaced, and the staircases' and the
    /// crossings' indices moved down by <paramref name="shift"/>.</summary>
    internal static void ApplyCutBack(bool atStart, List<Vector2> path, List<Vector2> cutPath, List<RoadSpatialGrid.PlannedPath> plans,
        RoadSpatialGrid.PlannedPath cutPiece, List<RoadStairSpan> stairs, List<RoadCrossing> crossings, int shift)
    {
        path.Clear(); path.AddRange(cutPath);
        plans[atStart ? 0 : plans.Count - 1] = cutPiece;
        foreach (RoadStairSpan s in stairs) { s.FromIndex -= shift; s.ToIndex -= shift; }
        foreach (RoadCrossing c in crossings) { c.FromIndex -= shift; c.ToIndex -= shift; }
    }

    /// <summary>The ridge or trench the road (<paramref name="plans"/>) is built on to a staircase onto a Location from its end
    /// (RoadStairRuns.RidgeToFoot of its end's piece on <paramref name="ground"/>: the ground before roads), null where none or where it arrives
    /// on a staircase (<paramref name="onStairs"/>): the one test of a start's road, asked by the refusals (<see cref="PlanEntryFrom"/>)
    /// and by the end mover for each point it would move to (<see cref="FromItsGround(Vector2, string, float?, bool, List{Vector2}, List{RoadSpatialGrid.PlannedPath}, List{RoadStairSpan}, List{RoadCrossing}, float, float?, Func{Vector2, float}, LayFromItsGround, bool, string?)"/>).</summary>
    private static RoadRidges.Stretch? EntryRidge(List<RoadSpatialGrid.PlannedPath> plans, bool atStart, RoadStairSpan? onStairs, RoadRules rules, Func<Vector2, float>? ground = null)
    {
        if (onStairs != null) return null;
        RoadSpatialGrid.PlannedPath endPiece = atStart ? plans[0] : plans[plans.Count - 1];
        return RoadStairRuns.RidgeToFoot(endPiece.Points, endPiece.Heights, atStart, ground ?? GroundBeforeRoads(GenerationWorld), rules);
    }

    /// <param name="meetsFrom">Why the road (its pieces, its end) with this way onto the landing would not meet the network as the
    /// rules allow, or null (<see cref="PlanEntry"/>): a road onto it that fails gives way to a staircase, a staircase that fails
    /// is not laid out again from the same start.</param>
    /// <param name="ways">The ways tried from this start (<see cref="PlanEntryTo"/>'s order); without the road, <paramref name="roadRefused"/>
    /// is why it was refused from here on the roads' pass.</param>
    /// <param name="wayIn">A road onto the landing: the road as it is planned with it as its last stretch (<see cref="PlanWayIn"/>),
    /// for the caller to take (<see cref="WayInPlan.Apply"/>) in place of its path, pieces and crossings.</param>
    /// <param name="lastResort">The arrival ladder's last resort (<see cref="PlanArrival"/>): nothing is laid out, and the road ends here
    /// nearby where its staircase onto the landing would climb less than a player's height (PlacedLocationShape.ArrivesNearby).</param>
    private static bool PlanEntryFrom(PlacedLocation placedLocation, PlacedLocationShape target, bool atStart, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, float width, int shift,
        Func<List<RoadSpatialGrid.PlannedPath>, Vector2, Func<RoadSpatialGrid.PlannedPath?, RoadStairSpan?, string?>> meetsFrom, float? farGround,
        out RoadSpatialGrid.PlannedPath? road, out RoadStairSpan? span, out string why, out WayInPlan? wayIn, RoadRules rules, EntryWays ways = EntryWays.Both, string? roadRefused = null,
        bool lastResort = false, EntryLayout? layout = null)
    {
        road = null;
        span = null;
        wayIn = null;
        var world = GenerationWorld;
        int index = atStart ? 0 : path.Count - 1;
        if (RoadEnd(atStart, path, plans, stairs, crossings, shift) is not var (end, height, onStairs)) { why = "no road at the end"; return false; }
        Func<RoadSpatialGrid.PlannedPath?, RoadStairSpan?, string?> meets = meetsFrom(plans, end);
        var tail = new List<Vector2>();
        if (atStart) for (int i = Mathf.Min(LocationApproachRequest.TailPoints, path.Count - 1); i >= 0; i--) tail.Add(path[i]);
        else for (int i = Mathf.Max(0, path.Count - 1 - LocationApproachRequest.TailPoints); i < path.Count; i++) tail.Add(path[i]);
        tail[tail.Count - 1] = end;
        var request = new LocationApproachRequest
        {
            RoadEnd = end, RoadHeight = height, Arriving = RoadStairRuns.ArrivingTravel(path, atStart ? plans[0] : plans[plans.Count - 1], end, atStart), Centre = placedLocation.Centre, RoadTail = tail,
            // The allowance from the record the road is searched with (a manual road's command budget scales it: ManualRoads.SearchRules).
            Reach = PlacedLocationReach, TotalExpansions = rules.EntryTotalExpansions, Stall = rules.EntryStall,
            Leg = rules.StairLegExpansions,
        };
        PlacedLocationRecord r = placedLocation.Record;
        string noRoad = "road: arrives on a staircase";
        if (onStairs == null && (ways & EntryWays.Road) != 0)
        {
            // The way in planned as the road's own last stretch (PlanWayIn), with the road as it stands from this start; the
            // last one planned is the road the way in returned was planned with.
            WayInRoad on = WayInRoad.Of(atStart, path, plans, stairs, crossings, shift, farGround);
            WayInPlan? last = null;
            road = RoadLocationEntry.Plan(request, target, width, (x, z) => GroundBeforeRoads(x, z, world), out noRoad, rules, RoadsNear,
                (List<Vector2> line, float landing, out string one) =>
                {
                    PlanWayIn(on, line, landing, placedLocation.Centre, width, out one, out WayInPlan? p, rules);
                    last = p;
                    return p;
                });
            if (road != null && last != null && ReferenceEquals(last.Entry, road))
            {
                // It meets the network as the road with it as its pieces and its new end would (EntryMeetingRefusal): the one
                // list's verdict, asked of each start, so a start that fails moves on to the next (its ridges PlanWayIn asks).
                if (meetsFrom(last.Plans, last.End(atStart))(road, null) is string roadMeets) { noRoad = "road: " + roadMeets; road = null; }
            }
            else road = null;
            if (road != null) { wayIn = last; why = ""; return true; }
        }
        else if (onStairs == null && roadRefused != null) noRoad = roadRefused;
        if ((ways & EntryWays.Stairs) == 0) { why = noRoad; return false; }
        // Outside the Mountains a road onto the landing or nothing, but at a boss's entrance or onto a measured entrance (ApproachStairsAt).
        // Nor down onto a custom location standing below the end: its fallback ends the road at its ring.
        if (ApproachStairsRefusal(placedLocation.Centre, placedLocation.Record.Prefab, rules, height, target) is string noStairsAt)
        {
            why = noRoad + "; stairs: " + noStairsAt;
            return false;
        }
        // The ladder's last resort (PlanArrival, every way level refused): no staircase is laid out; the road ends here, as it
        // stands from this start, where its staircase onto the landing would climb less than a player's height
        // (PlacedLocationShape.ArrivesNearby: RoadStairRuns.ClimbsUnderAPlayer of the heights, the road's end against the
        // target's ground, in place of ReachRise), the Location reached nearby; else nothing from this start.
        if (lastResort)
        {
            if (target.ArrivesNearby(end, height)) { why = ""; return true; }
            why = noRoad + "; stairs: " + NotNearbyRefusal;
            return false;
        }
        // Nor from a road built as a ridge or a trench to its foot (RoadStairRuns.RidgeToFoot): PlanEntry starts it lower.
        RoadSpatialGrid.PlannedPath endPiece = atStart ? plans[0] : plans[plans.Count - 1];
        if (EntryRidge(plans, atStart, onStairs, rules) is { } ridge)
        {
            System.Threading.Interlocked.Increment(ref RoadStairRuns.RidgesToFeet);
            why = noRoad + "; stairs: " + RoadStairRuns.RidgeRefusal(ridge);
            return false;
        }
        // Where it starts, the road's end is a level landing (RoadPitches.LandEnd):
        // limited again with that end held; where that does not fit, no staircase from it.
        List<float>? landed = onStairs == null ? new List<float>(endPiece.Heights) : null;
        List<float>? landedGrades = endPiece.Grades;
        (bool start, bool end) landedEnds = endPiece.Landed;
        if (landed != null && !RoadPitches.LandEnd(rules, endPiece.Points, landed, atStart, RoadGrade.Configured, out landedGrades,
                out landedEnds, endPiece.Grades, endPiece.Held, endPiece.Landed))
        {
            why = noRoad + "; stairs: " + ApproachLandingRefusal;
            return false;
        }
        StairContinuation? top = onStairs == null ? null
            : RoadStairRuns.TopAt(end, height, StairRun.FromPlan(onStairs.FromPoint, onStairs.ToPoint, RoadStairRuns.WidthOf(onStairs.Plan), onStairs.Plan).Pieces, RoadStairRuns.WidthOf(onStairs.Plan));
        // The same start onto the same landing lays the same staircase: a failed one is not laid out again.
        // Roads to a location come in on its one aimed ring point, and each failing layout cost seconds: one
        // location took 36 of them, 34 s (the game's slowest islands 570 s).
        var failedKey = ((LocationKey(placedLocation.Centre), target.Entrance), Mathf.RoundToInt(end.x / EntryStartCell), Mathf.RoundToInt(end.y / EntryStartCell),
            Mathf.RoundToInt(height), top.HasValue);
        string noStairs;
        // Laid out on the ground its kit will hold it up on (RoadStairRuns.PlanningGround, one owner): the lattice, the location's
        // preload in its footprint. On the location's own ground out to its grid's edge, a flight up the slope just past the
        // footprint was priced on the grid's metres and held up on the continuous ground between them.
        RoadStairRuns.LayoutGround planning = RoadStairRuns.LayoutGround.Lattice(world);
        Func<float, float, float> stairGround = planning.Read;
        // And a location whose landing no staircase reached from EntryStairsPerLocation starts gets no more: its
        // roads may still go on as road. Three locations took 84 layouts and 65 s there.
        m_entryStairsTried.TryGetValue(failedKey.Item1, out int triedHere);
        if (m_entryStairsFailed.TryGetValue(failedKey, out string? failed)) { span = null; noStairs = failed; }
        else if (triedHere >= rules.EntryStairsPerLocation) { span = null; noStairs = FormattableString.Invariant($"no staircase from {triedHere} other starts, none laid out again"); }
        else
        {
            System.Threading.Interlocked.Increment(ref EntryStairLayouts);
            span = layout != null ? layout(request, target, out noStairs)
                : RoadStairRuns.PlanPlacedLocationApproach(request, r.Yaw, r.Ops, planning, (x, z) => RoadBiome.At(world, x, z), world.GetSeed(),
                    out noStairs, rules, r.RockRadius, RoadLocationProtection.KeepsGround, r.Rocks, r.KeepSmallRocks, r.Root, top, placed: target);
            if (span == null)
            {
                EntryStairsNotLaid(failedKey, noStairs, triedHere);
            }
        }
        // One climbing less than a player's height is not built (RoadStairRuns.ClimbsUnderAPlayer), from the road's end or carried
        // on from the top of its own staircase: judged by its legs where it was laid out (a crest's legs are known only then), and
        // where none was (the layout search refused every layout first, StairLayout.PastARest, or no more are laid out), by the
        // heights alone: an end the target says arrives on it (PlacedLocationShape.Arrives, within ReachRise, under a player's
        // height) climbs less onto it. Either way the road ends where it would have met it, as it stands from this start, and the
        // Location is reached there; else none from this start. Asked of the laid staircase only, a start whose layouts the
        // search refused was refused though its end arrived.
        bool underAPlayer = span != null && RoadStairRuns.ClimbsUnderAPlayer(span.Plan);
        if (underAPlayer) span = null;
        if (span == null && target.Arrives(end, height)) { why = ""; return true; }
        if (underAPlayer)
        {
            noStairs = FormattableString.Invariant($"{RoadStairRuns.UnderAPlayerRefusal}, its road's end at ({end.x:F1}, {end.y:F1}) not on the landing");
            EntryStairsNotLaid(failedKey, noStairs, triedHere);
        }
        if (span != null)
        {
            // It may touch the road's own staircase where the road ends on it, or just past its top: a road
            // that climbed to the ring by a staircase and ran its last metres on was refused "on another
            // staircase" at a frost cave.
            string conflict = RoadStairRuns.LocationConflict(span.Plan, placedLocation.Centre, path, index, stairGround, world, stairs,
                rules, onStairs != null || RoadStairRuns.EndsOnStairs(end, stairs) ? end : null, request.Arriving, request.RoadHeight);
            // On the levelled-area fallback, ending beside an entrance's mouth rather than on its landing (PlacedLocation.BesideAMouth):
            // refused as a failed layout, the next start or target tried.
            if (conflict == "" && placedLocation.BesideAMouth(target, LocationEndOf(span.Plan, end)) is string beside)
            {
                conflict = beside;
                EntryStairsNotLaid(failedKey, beside, triedHere);
            }
            // Laid out and clear of the location, but meeting the network as the rules forbid: as a failed layout, not laid
            // out again from this start, and counted toward the location's EntryStairsPerLocation.
            if (conflict == "" && meets(null, span) is string stairsMeet)
            {
                conflict = stairsMeet;
                EntryStairsNotLaid(failedKey, stairsMeet, triedHere);
            }
            if (conflict == "")
            {
                // The road's end as it is laid with it: its landing for the foot and its mark of the staircase it meets.
                List<float>? heldHeights = landed != null ? new List<float>(endPiece.Heights) : null;
                var held = (endPiece.Grades, endPiece.Landed, endPiece.StairAtStart, endPiece.StairAtEnd);
                if (landed != null)
                {
                    for (int i = 0; i < landed.Count; i++) endPiece.Heights[i] = landed[i];
                    (endPiece.Grades, endPiece.Landed) = (landedGrades, landedEnds);
                }
                MarkFromTheEnd(endPiece, atStart, span, onStairs);
                // Its ends met as the road would be stored with it, by the one finished-connection verdict the road's final
                // check gives them (EntryStairsEnds: RoadStairRuns.ConnectionRefusal, the stair-end audit's reader). One with no
                // way off an end, or a top off its road, is a failed layout here, as one meeting the network as the rules forbid
                // is, and the next start, the next target (the fallback) or the ring is tried; refused only at the final check,
                // the road was refused with it and its location's fallback never tried.
                string? noWayOff = EntryStairsEnds(placedLocation, path, plans, stairs, crossings, span, shift == 0, out Vector2 offAt, rules);
                // The mirror of a top: a foot refused so, where the road meets the staircase at
                // its foot (a staircase down into a pit meets its road at its top), is judged once more with the road's end held to
                // the foot's walk, as a road staircase's top holds its road to its top floor (RoadStairRuns.TopOntoSurface: the road on
                // from the floor's far edge at its height): the foot where it is walked (StairLayout.WalkedFoot: its first stair's
                // low edge over a sunk step, never the sunk step's own low edge a rise under it, which is buried in the road on
                // purpose), and the road's end landing (RoadPitches.LandEnd, the one owner of a road's end landing) is laid again
                // at that height. Kept where the same verdict then passes; else as it was. Which end meets the road is read by the
                // end reader (RoadStairRuns.FootEnd and TopEnd, on the ground it was laid on).
                if (noWayOff != null && landed != null && RoadStairRuns.FootEnd(span.Plan, stairGround, rules) is { Edge: Vector3 footWalk }
                    && StairLayout.WalkedFoot(span.Plan) is Vector3 walkedFoot
                    && !(RoadStairRuns.TopEnd(span.Plan, stairGround, rules) is { Edge: Vector3 topWalk }
                        && Vector2.Distance(new Vector2(topWalk.x, topWalk.z), end) < Vector2.Distance(new Vector2(footWalk.x, footWalk.z), end)))
                {
                    int last = atStart ? 0 : landed.Count - 1;
                    var atTheFoot = new List<float>(heldHeights!) { [last] = walkedFoot.y };
                    if (FloatBits.Abs(landed[last] - walkedFoot.y) > 1e-3f
                        && RoadPitches.LandEnd(rules, endPiece.Points, atTheFoot, atStart, RoadGrade.Configured, out var footGrades, out var footEnds,
                            held.Grades, endPiece.Held, held.Landed))
                    {
                        for (int i = 0; i < atTheFoot.Count; i++) endPiece.Heights[i] = atTheFoot[i];
                        (endPiece.Grades, endPiece.Landed) = (footGrades, footEnds);
                        // Refused still: the road is kept as it was (restored below) and refused for the verdict it had as it was,
                        // not for the held layout's, which is not the one kept.
                        if (EntryStairsEnds(placedLocation, path, plans, stairs, crossings, span, shift == 0, out _, rules) is null)
                        {
                            noWayOff = null;
                            System.Threading.Interlocked.Increment(ref EntryFeetHeld);
                        }
                    }
                }
                if (noWayOff != null)
                {
                    if (heldHeights != null) for (int i = 0; i < heldHeights.Count; i++) endPiece.Heights[i] = heldHeights[i];
                    (endPiece.Grades, endPiece.Landed, endPiece.StairAtStart, endPiece.StairAtEnd) = held;
                    conflict = FormattableString.Invariant($"{noWayOff} at ({offAt.x:F1}, {offAt.y:F1})");
                    EntryStairsNotLaid(failedKey, conflict, triedHere);
                    System.Threading.Interlocked.Increment(ref EntryStairsEndsRefused);
                }
                else
                {
                    why = "";
                    return true;
                }
            }
            noStairs = conflict;
            span = null;
        }
        why = noRoad + "; stairs: " + noStairs;
        return false;
    }

    /// <summary>
    /// Why a staircase onto a placed location's landing (<paramref name="span"/>, from the road's end, <see cref="PlanEntryFrom"/>)
    /// may not be laid for its ends, and where (<paramref name="at"/>); null where it may: the one finished-connection verdict
    /// the road's final check gives it (<see cref="RoadRefusal"/>: RoadStairRuns.ConnectionRefusal, its ring checks and the
    /// stair-end audit's reader, StairEnds.Read through RoadStairRuns.NoWayOff), asked of it alone, as the road would be stored
    /// with it (<see cref="Written"/> with the entry, <see cref="AsWritten"/>, StairEnds.GroundOf), the road's own staircases
    /// joined to it as the final check joins them. <paramref name="pathIndexed"/>: the road's staircases still indexed along
    /// <paramref name="path"/> (no points cut from its start), so they are recorded at its points as generation lays them.
    /// </summary>
    private static string? EntryStairsEnds(PlacedLocation placedLocation, List<Vector2> path, List<RoadSpatialGrid.PlannedPath> plans,
        List<RoadStairSpan> stairs, List<RoadCrossing> crossings, RoadStairSpan span, bool pathIndexed, out Vector2 at, RoadRules rules)
    {
        var entries = new List<(PlacedLocation placedLocation, RoadSpatialGrid.PlannedPath? road, RoadStairSpan? stairs, EntranceArrivals.Arrival? arrival)> { (placedLocation, null, span, null) };
        WrittenRoad written = Written(plans, crossings, stairs, entries, new(), rules, pathIndexed && path.Count > 1 ? path : null);
        StairRun? entry = written.Footprint.Runs.Find(r => ReferenceEquals(r.plan, span.Plan)).run;
        using (AsWritten(written.Footprint))
            return RoadStairRuns.ConnectionRefusal(new[] { span }, plans, out at, rules, written.Footprint.Runs.ConvertAll(r => r.run),
                run => StairEnds.GroundOf(GenerationWorld, rules), judged: run => ReferenceEquals(run, entry));
    }

    /// <summary>Staircases onto placed locations' landings refused as they were planned for their ends (<see cref="EntryStairsEnds"/>).</summary>
    internal static int EntryStairsEndsRefused;

    /// <summary>Staircases onto placed locations' landings whose foot, refused as laid, passed with the road's end held to its walk
    /// (<see cref="PlanEntryFrom"/>).</summary>
    internal static int EntryFeetHeld;

    /// <summary>Roads refused at their final check for a staircase of their own whose start pad its own cuts dig away
    /// (RoadEndRing.DugAway).</summary>
    internal static int PadsDugAwayRefused;

    /// <summary>The network's road points within <paramref name="within"/> of a point (any thread: the grid is read under its lock).</summary>
    internal static IEnumerable<(Vector2 at, float height)> RoadsNear(Vector2 p, float within)
    {
        foreach (RoadSpatialGrid.RoadPoint q in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(p.x, 0f, p.y), within))
            if (q.IsRoad && (q.p - p).sqrMagnitude <= within * within) yield return (q.p, q.h);
    }

    /// <summary>Why no approach is laid from a road's end (<see cref="PlanEntryFrom"/>): its last
    /// metres cannot be levelled for its foot within the grade cap (RoadPitches.LandEnd).</summary>
    internal const string ApproachLandingRefusal = "the road's end cannot be levelled for the approach's foot within the grade cap";

    /// <summary>Why a road's end is not ended nearby on the arrival ladder's last resort (<see cref="PlanEntryFrom"/>): off the target's way in, or
    /// off its ground by a player's height or more (PlacedLocationShape.ArrivesNearby).</summary>
    /// <summary>Where an approach staircase ends at its Location: the point its finished foot meets the Location's ground
    /// (StairPlan.LocationMeet), else whichever of its foot and top lies further from its road's end <paramref name="roadEnd"/>.</summary>
    internal static Vector2 LocationEndOf(StairPlan plan, Vector2 roadEnd)
    {
        if (plan.LocationMeet is Vector2 meet) return meet;
        Vector2 top = new(plan.End.x, plan.End.z);
        if (plan.Foot is not Vector3 f) return top;
        Vector2 foot = new(f.x, f.z);
        return Vector2.Distance(foot, roadEnd) > Vector2.Distance(top, roadEnd) ? foot : top;
    }

    internal const string NotNearbyRefusal = "not nearby: off the landing's way in or a player's height or more off it";

    /// <summary>A staircase laid from the road's own end (<see cref="PlanEntryFrom"/>, its From end
    /// the road's end) marked on the road's end piece there (RoadSpatialGrid.PlannedPath.StairAtStart, StairAtEnd): the
    /// road that meets it. Not where the road ends on a staircase (<paramref name="onStairs"/>): no road meets it.</summary>
    private static void MarkFromTheEnd(RoadSpatialGrid.PlannedPath piece, bool atStart, RoadStairSpan span, RoadStairSpan? onStairs)
    {
        if (onStairs != null) return;
        if (atStart) piece.StairAtStart = (span, false); else piece.StairAtEnd = (span, false);
    }

    /// <summary>Where a road was laid again with its raised feet's stairs added (<see cref="WithStairsAdded{T}"/>).</summary>
    internal enum StairsAddedAt { Planning, Commit, Trial, Manual }

    /// <summary>Roads laid again with their raised feet's stairs added, and of them those then planned or built, by where
    /// (<see cref="StairsAddedAt"/>: planning, generation's commit; trials and manual roads are not counted).</summary>
    internal static int m_stairsAddedPlanning, m_stairsAddedPlanningSaved, m_stairsAddedCommit, m_stairsAddedCommitSaved;

    /// <summary>Whether a foot of <paramref name="st"/> stands on a raised landing (StairPlan.FootRaised,
    /// StairLayout.StairsDownTo) that <paramref name="refused"/> names: at or round its landing, within the reach its landing is
    /// judged over (RoadStairRuns.FootBackReach, RoadStairRuns.LandingRaised) of its foot's path point or its road's end there,
    /// by where it was refused or any point it marks; any raised foot where no refusal is given (the road's planning, whose
    /// grade refusals name no point).</summary>
    private static bool RaisedFootNamed(RoadStairSpan st, Refusal? refused)
    {
        if (st.Existing || st.Plan.FootRaised <= 0f || st.Plan.FootRaisedAt is not Vector2 at) return false;
        if (refused == null) return true;
        Vector2 end = st.Plan.Foot is Vector3 f ? RoadStairRuns.RoadEndAt(st.Plan, new Vector2(f.x, f.z)) : at;
        bool Near(Vector2 p) => Vector2.Distance(p, at) <= RoadStairRuns.FootBackReach || Vector2.Distance(p, end) <= RoadStairRuns.FootBackReach;
        return Near(refused.At) || refused.Marks.Any(Near);
    }

    /// <summary>The staircases a road lays (<paramref name="road"/>: its own, its approaches, its ways onto placed locations'
    /// landings), as its final check reads them (<see cref="RoadRefusal"/>'s laying).</summary>
    private static IEnumerable<RoadStairSpan> Laying(PlannedRoad road)
    {
        foreach (RoadStairSpan st in road.Stairs) if (!st.Existing) yield return st;
        foreach (var entry in road.Entries) if (entry.stairs != null) yield return entry.stairs;
    }

    /// <summary>Whether <paramref name="refused"/> names the foot of <paramref name="st"/> on its sunk step
    /// (StairLayout.SinkStep, StairPlan.SunkPieces): the end reader read that step, not buried on the finished ground, as the
    /// foot's last stair, and the refusal is at its low edge (the end's edge, its row's middle), within a stair's run
    /// (StairLayout.PieceRun) of it, for a foot with no way off or not finished (RoadStairRuns.NoWayOffItsEnd, FootUnfinished).</summary>
    internal static bool SunkFootNamed(RoadStairSpan st, Refusal refused)
    {
        StairPlan plan = st.Plan;
        if (st.Existing || plan.SunkPieces <= 0 || plan.Foot is not Vector3 foot) return false;
        if (refused.Reason != RoadStairRuns.NoWayOffItsEnd && refused.Reason != RoadStairRuns.FootUnfinished) return false;
        Vector2 low = new Vector2(foot.x, foot.z) - StairLayout.Forward(plan.StartHeading) * StairLayout.PieceRun;
        return Vector2.Distance(refused.At, low) <= StairLayout.PieceRun;
    }

    /// <summary>
    /// A road refused (<paramref name="refused"/>) at a foot of its own whose sunk
    /// step stands unburied on the finished ground (<see cref="SunkFootNamed"/>: the start pad left out over the falling ground
    /// beside it, the step standing out of it beside the road), laid once more as it is with that step dropped
    /// (StairLayout.DropSunkFoot: the foot its first stair, at the road's height, its pad as before) and asked again, once, by
    /// the one list (<see cref="RoadRefusalOnce"/>). <c>asked</c> false where none was named; else the
    /// verdict asked again, with what the road then writes in <paramref name="written"/>. Refused again, the steps are laid
    /// back: every plan as it was. No check is left out: the foot is read again by the one end reader on the finished ground.
    /// </summary>
    internal static (bool asked, Refusal? refusal) WithSunkFeetDropped(PlannedRoad road, Refusal refused, out WrittenRoad? written, RoadRules rules)
    {
        written = null;
        var named = Laying(road).Where(st => SunkFootNamed(st, refused)).ToList();
        if (named.Count == 0) return (false, null);
        var before = named.ConvertAll(st => st.Plan.Copy(deepPieces: true));
        foreach (RoadStairSpan st in named) StairLayout.DropSunkFoot(st.Plan);
        System.Threading.Interlocked.Increment(ref m_sunkFeetDropped);
        Refusal? again = RoadRefusalOnce(road, out written, rules);
        if (RoadsLog)
            Log.LogInfo(FormattableString.Invariant(
                $"[FOOT] refused ({refused.Reason} at ({refused.At.x:F1}, {refused.At.y:F1})) on a foot's sunk step not buried: laid again with {named.Count} step(s) dropped: {(again == null ? "passes" : "refused (" + again.Reason + ")")}"));
        if (again == null) { System.Threading.Interlocked.Increment(ref m_sunkFeetDroppedSaved); return (true, null); }
        for (int i = 0; i < named.Count; i++) named[i].Plan.Restore(before[i]);
        written = null;
        return (true, again);
    }

    internal static int m_sunkFeetDropped, m_sunkFeetDroppedSaved;

    /// <summary>Whether a road refused with <paramref name="stairs"/> (for <paramref name="refused"/>, where it names a point)
    /// is laid once more with stairs added (<see cref="WithStairsAdded{T}"/>, its one reader): a foot of its own kept on the
    /// shorter flight on a raised landing that the refusal names (<see cref="RaisedFootNamed"/>).</summary>
    private static bool NeedsStairsAdded(IEnumerable<RoadStairSpan>? stairs, Refusal? refused = null) =>
        stairs != null && stairs.Any(st => RaisedFootNamed(st, refused));

    /// <summary>
    /// The one owner of a road whose raised foot landing cannot be built (StairLayout.StairsDownTo's rule: where the
    /// earthwork can't, the stair is added): <paramref name="again"/>, this road's own lay once more (never a search again),
    /// with only the feet of <paramref name="stairs"/> on a raised landing that <paramref name="refusal"/> names
    /// (<see cref="RaisedFootNamed"/>) laid with their stair added, by their foot's path point (StairPlan.FootRaisedAt), with
    /// those <paramref name="already"/> added; every other foot as it was. Asked once where a road was refused so
    /// (<see cref="NeedsStairsAdded"/>): where it is planned (PlanCandidate: the one landing acceptance refused it), at
    /// generation's commit (GenerateRoadCore: the one list, RoadRefusal), for a marked manual road (ManualRoads) and an
    /// approach trial (TrialBuilds) alike. <paramref name="refused"/> reads whether it was refused again; counted, but for
    /// trials and manual roads, in the generation log.
    /// Whether it is laid again is this owner's question too (<see cref="NeedsStairsAdded"/>), asked of what the caller knows:
    /// at generation's commit, for a trial and for a manual road the refusal it was refused with (none: not refused, not laid
    /// again); at planning (<see cref="StairsAddedAt.Planning"/>) no refusal, any raised foot (its grade refusals name no point);
    /// and none where the caller has no way to lay it again (<paramref name="again"/> null). Returns whether it was laid again
    /// (ran) and, where it was, what <paramref name="again"/> gave.
    /// </summary>
    internal static (bool ran, T result) WithStairsAdded<T>(IEnumerable<RoadStairSpan>? stairs, IReadOnlyCollection<Vector2>? already,
        Func<IReadOnlyCollection<Vector2>, T>? again, Func<T, bool> refused, StairsAddedAt at, Refusal? refusal = null)
    {
        if (again == null || (refusal == null && at != StairsAddedAt.Planning) || !NeedsStairsAdded(stairs, refusal)) return (false, default!);
        var set = already != null ? new HashSet<Vector2>(already) : new HashSet<Vector2>();
        foreach (RoadStairSpan st in stairs!)
            if (RaisedFootNamed(st, refusal)) set.Add(st.Plan.FootRaisedAt!.Value);
        if (at == StairsAddedAt.Planning) System.Threading.Interlocked.Increment(ref m_stairsAddedPlanning);
        else if (at == StairsAddedAt.Commit) System.Threading.Interlocked.Increment(ref m_stairsAddedCommit);
        T result = again(set);
        if (!refused(result))
        {
            if (at == StairsAddedAt.Planning) System.Threading.Interlocked.Increment(ref m_stairsAddedPlanningSaved);
            else if (at == StairsAddedAt.Commit) System.Threading.Interlocked.Increment(ref m_stairsAddedCommitSaved);
        }
        return (true, result);
    }

    /// <summary>The staircases on <paramref name="path"/> laid out from the stair
    /// steps the last search bought; false when one cannot be laid, <paramref name="refused"/> then what the lay ended on
    /// (RoadStairRuns.Lay), null where no lay was made.</summary>
    private static bool TryLayStairs(IReadOnlyList<(Vector2 from, Vector2 to)> steps, List<Vector2> path, List<RoadCrossing> crossings,
        RoadLocationProtection.Targets locations, IReadOnlyCollection<Vector2>? stairsAddedAt, out List<RoadStairSpan> stairs, RoadRules rules,
        out RoadStairRuns.LayRefusal? refused)
    {
        stairs = new List<RoadStairSpan>();
        refused = null;
        if (steps.Count == 0) return true;
        List<RoadStairSpan>? laid = RoadStairRuns.Lay(path, steps, crossings, GenerationWorld, rules, out refused, locations, stairsAddedAt);
        if (laid == null) return false;
        stairs = laid;
        return true;
    }

    /// <summary>
    /// Convenience overload using Vector3 positions (extracts X/Z as Vector2).
    /// </summary>
    public static bool GenerateRoad(
        Vector3 startPos, float startRadius,
        Vector3 endPos, float endRadius,
        float width, RoadRules rules, string? label = null) =>
        GenerateRoad(startPos, startRadius, endPos, endRadius, width, label, null, rules);

    internal static bool GenerateRoad(
        Vector3 startPos, float startRadius,
        Vector3 endPos, float endRadius,
        float width, string? label, List<Vector2>? networkHints, RoadRules rules)
    {
        return GenerateRoad(
            new Vector2(startPos.x, startPos.z), startRadius,
            new Vector2(endPos.x, endPos.z), endRadius,
            width, label, networkHints, rules);
    }

    #endregion

    #region Location Data

    public struct LocationData
    {
        public Vector3 SpawnPoint;
        public float SpawnRadius;
        public List<(string name, Vector3 position, float radius)> AllLocations;
    }

    private static IEnumerable<bool> GatherLocationSteps(ZoneSystem zones,RoadRules rules,RoadPreparation preparation,Action<LocationData?> complete)
    {
        // Snapshot the live ValueCollection in one main-thread operation; no live enumerator crosses a frame.
        var source=zones.GetLocationList()?.ToArray();
        preparation.BeginStage("Copying world locations",source?.Length ?? 0,"locations"); yield return true;
        if(source==null || source.Length==0) { Log.LogWarning("No location instances found"); complete(null); yield break; }
        Vector3? spawn=null; float radius=0;
        var all=new List<(string name,Vector3 position,float radius)>();
        foreach(var location in source)
        {
            var item=(location.m_location.m_prefab.name!,location.m_position,location.m_location.m_exteriorRadius);
            if(item.Item1=="StartTemple") { spawn=item.Item2; radius=item.Item3; all.Add(item); }
            // HARD RULE: a location the game leaves for a player to find is never a destination (PlacedLocations.PlayerDecides).
            else if(PlacedLocations.PlayerDecides(item.Item1,location.m_location.m_unique,location.m_location.m_iconPlaced,location.m_location.m_iconAlways,rules)) { }
            else all.Add(item);
            if(preparation.Checkpoint()) yield return true;
        }
        if(!spawn.HasValue) { Log.LogWarning("Could not find spawn point (StartTemple)"); spawn=Vector3.zero; }
        Log.LogDebug($"Found spawn at {spawn.Value}, {all.Count} total locations");
        complete(new LocationData {SpawnPoint=spawn.Value,SpawnRadius=radius,AllLocations=all});
    }

    /// <summary>Whether a location is a destination on <paramref name="island"/>: on it, a road location, in a biome the
    /// network allows, and not in a zone the network goes round (NetworkCutoff.Avoids: it is not chosen, so it neither
    /// ranks its island nor takes a location in its quota).</summary>
    private static bool IsIslandDestination(Island island, (string name, Vector3 position, float radius) location,
        WorldGenerator world, RoadRules rules) =>
        island.ContainsPoint(location.position) && IsRoadLocation(location.name, rules)
        && rules.Allows(RoadBiome.OfLocation(world, new Vector2(location.position.x, location.position.z)))
        && !NetworkCutoff.Avoids(location.position);

    /// <summary>Whether a road may go to <paramref name="locationName"/>: never to one LocationRules says is never a destination (Hildir's quest
    /// Locations, left for a player as the game leaves them), else a listed priority or a custom Location.</summary>
    private static bool IsRoadLocation(string locationName, RoadRules rules)
    {
        if (LocationRules.For(locationName).NeverADestination) return false;
        return LocationPriorities.ContainsKey(locationName) ||
               IsCustomLocation(locationName, rules);
    }

    internal static bool IsCustomLocation(string name, RoadRules rules)
    {
        var active = GenerationRules(rules);
        return RegisteredLocationNames.Contains(name) || active.CustomLocations.Contains(name)
            || active.RequiredLocations.Contains(name);
    }

    /// <summary>Destinations protected inside a selected island. Only the configured required names
    /// also add islands beyond the selection share (RoadNetworkSelection.Islands).</summary>
    internal static bool IsRequiredLocation(string name, RoadRules rules) => IsBossLocation(name)
        || rules.RequiredLocations.Contains(name);

    private static List<(string name, Vector3 position, float radius)> SelectIslandDestinations(
        Island island, List<(string name, Vector3 position, float radius)> locations, int quota, RoadRules rules)
    {
        var candidates = new List<(string name, Vector3 position, float radius)>(locations);
        var selected = RoadNetworkSelection.Destinations(candidates, quota, island.ApproxArea,
            name => GetLocationPriority(name, rules), name => IsRequiredLocation(name, rules), GenerationWorld?.GetSeed() ?? 0);
        return selected;
    }

    /// <summary>Up to <paramref name="count"/> replacements on <paramref name="island"/> for destinations that ended unreached
    /// (<see cref="ReplaceUnreachedRounds"/>), by the selection's own rule (<see cref="RoadNetworkSelection.Replacements"/>) over the
    /// same candidates as <see cref="SelectIslandDestinations"/>: never one already chosen or tried
    /// (<paramref name="tried"/>), one the network already reaches, nor one that would get no road
    /// (<see cref="PlacedLocations.NoRoadAsReplacement"/>).</summary>
    private static List<(string name, Vector3 position, float radius)> SelectReplacements(Island island,
        List<(string name, Vector3 position, float radius)> locations, IReadOnlyList<(string name, Vector3 position, float radius)> kept,
        ISet<(float, float)> tried, int count, RoadRules rules)
    {
        var candidates = new List<(string name, Vector3 position, float radius)>(locations);
        bool Excluded((string name, Vector3 position, float radius) c)
        {
            var centre = new Vector2(c.position.x, c.position.z);
            return tried.Contains(LocationKey(centre)) || PlacedLocations.NoRoadAsReplacement(centre) || Reached(c.position, c.radius, rules, c.name);
        }
        return RoadNetworkSelection.Replacements(candidates, kept, Excluded, count, island.ApproxArea, name => GetLocationPriority(name, rules),
            GenerationWorld?.GetSeed() ?? 0);
    }

    private static int GetLocationPriority(string locationName, RoadRules rules)
    {
        if (LocationPriorities.TryGetValue(locationName, out int priority))
            return priority;

        if (IsCustomLocation(locationName, rules))
            return CustomLocationPriority;

        return DefaultPriority;
    }

    #endregion

    #region Island Road Strategies

    private static void GenerateIslandRoads(
        Island island,
        List<(string name, Vector3 position, float radius)> islandLocations,
        RoadRules rules, Vector3? overrideStart = null,
        float overrideStartRadius = 0f,
        Replacer? replace = null, IslandRoute? resume = null)
    {
        RoadLifecycleManager.ThrowIfCancellationRequested();
        if (islandLocations.Count == 0) return;
        
        // The root of the island's planner tree: the spawn's Location on the island holding it, else none (the tree starts from a destination).
        Vector3? startPos = overrideStart;
        float startRadius = overrideStart.HasValue ? overrideStartRadius : 0f;
        
        Log.LogDebug($"Island {island.Id}: {islandLocations.Count} locations");
        
        IslandActivity?.Stage("Connecting");
        GenerateRoutedRoads(startPos, startRadius, islandLocations, rules, replace, island.Id, resume);
    }

    #endregion

    #region Utility Methods

    /// <summary>
    /// Everything that reads Unity (location prefabs out of AssetBundles, the
    /// location footprint index, saved placement heights) done here, on the main
    /// thread, and then preparation sealed, so a worker that misses names the
    /// miss instead of loading an asset: Unity refuses asset loads off the
    /// main thread. Throws, having logged why, when the footprint index could
    /// not be built (PrepareAndSeal returns false instead). The caller must
    /// Unseal() in a finally.
    /// With <paramref name="seal"/> false (a staged queue prepared again during play, <see cref="BeginStagedResume"/>) nothing is
    /// sealed, though the caches of the preparation before still go (LocationLevelling.Prepared): the game's own lookups go on
    /// meanwhile, and its island's workers read sealed on their own threads
    /// (StagedIslands.WorksOnThisThread).
    /// </summary>
    private static IEnumerable<bool> PrepareAndSealSteps(RoadPreparation preparation, bool seal = true)
    {
        if(LocationLevelling.PrimeIncremental!=null && (LocationLevelling.CanPrimeIncrementally?.Invoke() ?? true))
            foreach(var step in RoadPreparation.Own(LocationLevelling.PrimeIncremental(preparation))) yield return step;
        else
        {
            preparation.BeginStage("Preparing location footprints"); yield return true;
            foreach(var step in RoadLocationProtection.PrimeSteps(preparation)) yield return step;
            preparation.BeginStage("Preparing saved placements"); yield return true;
            LocationLevelling.Prime?.Invoke();
        }
        if(RoadLocationProtection.InstalledButUnprepared)
        {
            Log.LogError("the location footprint index could not be built, so no road could avoid a POI. " +
                         "No roads were generated. This is a gap in preparation, not in the world.");
            throw new InvalidOperationException("Road location preparation failed; no network was published.");
        }
        preparation.BeginStage("Finishing road preparation"); yield return true;
        if (seal) LocationLevelling.Seal();
        else LocationLevelling.Prepared();
    }

    /// <summary>A search outside generation handed to a worker (ManualRoads.BeginSearch): the generation's own preparation
    /// (<see cref="PrepareAndSealSteps"/>) drained here on the main thread before it starts, so the worker reads only what was
    /// prepared and a lookup that missed is refused (LocationLevelling.RefuseAfterSealing), never an asset load or a shared
    /// dictionary write off the main thread, as for a generation's island workers. Undone by <see cref="UnsealAfterSearch"/>.</summary>
    internal static void PrepareAndSealForSearch()
    {
        using var preparation = new RoadPreparation(p => PrepareAndSealSteps(p));
        try { preparation.Drain(); }
        catch { LocationLevelling.Unseal(); throw; }
    }

    /// <summary>The worker of <see cref="PrepareAndSealForSearch"/> has ended (main thread): preparation opened again and its
    /// misses reported, as at a generation's end (<see cref="CompleteGeneration"/>).</summary>
    internal static void UnsealAfterSearch()
    {
        LocationLevelling.Unseal();
        ReportMissesAfterSealing();
    }

    private static void ReportMissesAfterSealing()
    {
        if (LocationLevelling.MissesAfterSealing > 0)
            Log.LogError($"{LocationLevelling.MissesAfterSealing} lookup(s) arrived after preparation closed; " +
                         "roads near those locations meet natural terrain. See the errors above for what was missing.");
    }

    /// <summary>Told when the network is reset (the world unloaded, or regenerated).</summary>
    public static Action? OnReset;

    public static void Reset()
    {
        bool cancelled = RoadLifecycleManager.IsGenerating || RoadLifecycleManager.LoadingNetwork;
        RoadLifecycleManager.CancelAndDrain();
        RoadLifecycleManager.AllowInitialRetry();
        if (!cancelled) ResetData();
        RoadNetworkPersistence.Reset();
    }

    /// <summary>
    /// Everything one generation starts afresh: its world and options, its searches (one per worker), and every counter and
    /// per-location note it keeps. The one reset a whole-world generation and an island's regeneration share.
    /// </summary>
    private static void ResetGenerationState(WorldGenerator world, RoadRules rules)
    {
        UseRunSearches(world, rules);
        ResetGenerationCounters();
        ResetDoors();
        ResetReverseLeg();
        EntranceArrivals.Reset();
        RoadLocationProtection.Reset();
        LocationWaysIn.Reset();
    }

    /// <summary>A run's world, record and searches (the main thread's and one per worker): the part of
    /// <see cref="ResetGenerationState"/> a staged queue resumed on a loaded network takes alone (<see cref="BeginStagedResume"/>),
    /// whose published islands' records the rest of that reset would wipe.</summary>
    private static void UseRunSearches(WorldGenerator world, RoadRules rules)
    {
        m_generationRules = rules;
        m_generationWorld = world;
        float clearance = RoadLocationProtection.Clearance(RoadConstants.RoadWidth);
        m_pathfinder = NewFinder(world, clearance, rules);
        m_threadPathfinders?.Dispose();
        s_newThreadFinder = () => NewFinder(world, clearance, rules);
        m_threadPathfinders = new System.Threading.ThreadLocal<RoadPathfinder?>(s_newThreadFinder, true);
    }

    /// <summary>One [DRESSCLIP] line for each distinct clip of a railing or parapet piece of a structure
    /// built into a location its road does not go to or a zone the network keeps (NetworkGround.Keep, its stored road's final
    /// check's record), then the totals. On the main thread, the generation finished: the locations' prefabs are read from the
    /// world here (SeededLocationTurn.InstancePrefabAt), never on a worker.</summary>
    private static void LogClips()
    {
        var built = new List<string>();
        foreach (StairRun run in StairStructures.Runs) built.Add(NetworkGround.ClipName(run));
        lock (m_recordGate)
            foreach (RoadCrossing c in m_roadCrossings)
                if (!c.Shared && BridgeStructures.HasDeck(c)) built.Add(NetworkGround.ClipName(c));
        foreach (string line in NetworkGround.ClipLines(built, SeededLocationTurn.InstancePrefabAt)) Log.LogInfo(line);
    }

    /// <summary>The counters and per-location notes of a generation (logs, reports, retry budgets per location).</summary>
    private static void ResetGenerationCounters()
    {
        NetworkGround.ForgetClips();
        CrossIslandReads.Reset();
        RoadTerrainSamples.ResetTotals();
        SearchStats.Reset();
        m_destinationsSelected = 0;
        m_destinationsConnected = 0;
        m_destinationsNotPlaced = 0;
        m_replacementsTried = m_replacementsReached = 0;
        RestoreReachedLocations();
        m_reachedOffLevel = 0;
        m_behindRidge = 0;
        m_carriedToEdge = 0;
        m_roadsGeneratedCount = s_roadNumbers = 0;
        m_roadsRefusedForGrade = 0;
        m_refusalReasons.Clear();
        s_islandTallies.Clear();
        m_lastFailure.Clear();
        ClearStairNotes();
        m_builtTo.Clear();
        m_entryStairsFailed.Clear();
        m_entryStairsTried.Clear();
        EntryStairLayouts = 0;
        EntryStairsEndsRefused = EntryFeetHeld = 0;
        PadsDugAwayRefused = 0;
        FinishedGradeRefused = FinishedWalkRefused = FinishedEndRefused = FinishedSpoilsRefused = FinishedLaidAlreadyFailing = FordEdgeRetried = FordEdgeBuilt = FordEdgeSearchedRound = 0;
        m_roadsWithNoRoute = 0;
        m_earthworkReroutes = 0;
        s_earthworkPoints = s_earthworkReads = s_earthworkCalls = s_earthworkFits = s_earthworkKnown = 0;
        System.Threading.Interlocked.Increment(ref s_earthworkCounterGen);
        s_worldGround = null;
        m_ridgeReroutes = 0;
        m_ridgeStairs = 0;
        m_pullReroutes = 0;
        m_offLandEnds = 0;
        RoadCrossingDetector.DeckLineWalkedIn = RoadCrossingDetector.DeckLineRefused = RoadCrossingDetector.DeckLineSpanDropped = 0;
        RoadPitches.ResetCounters();
        RoadSpatialGrid.ResetLocationLandings();
        m_corridorSnapped = 0;
        m_sameSideDropped = m_joiningDropped = m_sameSideFromItsRoad = m_sameSideFromItsRoadRefused = 0;
        m_ringKeptDropped = m_ringKeptFromItsRoad = m_ringKeptFromItsRoadRefused = m_ringFartherFromItsRoad = m_ringFartherKept = 0;
        m_lastResortDestinations = m_lastResortReached = m_viaductEndsTriedAgain = m_viaductEndsPlanned = 0;
        m_componentsStitched = m_componentStitchAttempts = 0;
        m_junctionFills = 0;
        RoadSpatialGrid.BendFallbacks.Clear();
        m_chainsShared = 0;
        RoadRide.Reset();
        m_humpsLevelled = 0; m_loneFlightsAsRoad = 0; m_gridFallbacks = 0; m_shapedFirst = 0; m_shapedFirstFellBack = 0; m_seamGroupsRounded = 0; m_seamsRounded = 0; m_seamGroupsLeft = 0;
        m_trialsRepeated = 0;
        RoadSpatialGrid.SwayKept = RoadSpatialGrid.SwayRefused = RoadSpatialGrid.SwayMoreEarth = RoadSpatialGrid.SwayKeptHeld = 0;
        RoadSpatialGrid.SwayPlainRefusedToo = RoadSpatialGrid.SwayTooShort = RoadSpatialGrid.SwayDroppedByKeepClear = RoadSpatialGrid.SwayKeptRoundCorner = RoadSpatialGrid.SwayNothingSwayed = 0;
        RoadSpatialGrid.SlopeSwayPlans = 0; System.Array.Clear(RoadSpatialGrid.SlopeSwayMillimetres, 0, 3);
        RoadPathfinder.SqueezeHits.Clear(); RoadPathfinder.ShoreFillCells.Clear();
        m_earthworkUnavoided = m_earthworkFinished = 0;
        RoadGrade.SteepestPlanned = 0f;
        m_inLocationSearchedRound = m_inLocationRefused = m_noKitSearchedRound = m_noKitRefused = m_builtSearchedRound = m_builtRefused = m_keptClearSearched = m_keptClearRefused = m_unknownGroundRefused = 0;
        s_noKitReads = s_noKitReadsAsStored = s_noKitBanWritten = s_builtReads = s_builtReadsAsStored = s_inLocationReads = s_inLocationReadsAsStored = 0;
        StairLayout.ClearSearchCost();
        DvergrViaduct.ForgetSaid();
        StructureEnds.ResetGateCounters();
        StructureEnds.FixedJudged = StructureEnds.FixedRefusedSite = StructureEnds.FixedRefusedBuild = StructureEnds.FixedPlannerRefused = StructureEnds.StepsCutTrenchRefused = StructureEnds.StepsOnARoadRefused = StructureEnds.FlushRidgeRefused = StructureEnds.FlushTrenchRefused = 0;
        StructureEnds.LowUpRepriced = StructureEnds.LowUpRepricedMoved = StructureEnds.LowDownRepriced = StructureEnds.LowDownRepricedMoved = StructureEnds.PairOpposite = StructureEnds.PairOppositeMoved = StructureEnds.PairRetried = StructureEnds.PairRetryPlans = StructureEnds.PairRetryPlanned = StructureEnds.PairRetriedFinished = StructureEnds.PairRetryFinishedBuilt = 0;
        m_deckFlights = m_bridgeDeckFlights = 0;
        StructureEnds.ShortFlightsSearched = StructureEnds.ShortFlightsLaid = StructureEnds.ShortFlightsNotReached = StructureEnds.ShortFlightsOffTheDeck = StructureEnds.ShortFlightsBlocked = StructureEnds.ShortFlightsOverCap = StructureEnds.PricedRefusedAtCommit = StructureEnds.RefusedPricedLaid = StructureEnds.PricedAsked = StructureEnds.PricedFresh = StructureEnds.PricedNotReached = StructureEnds.PricedOffTheDeck = StructureEnds.PricedBlocked = StructureEnds.PricedOverCap = StructureEnds.PricedPastMost = 0;
        StructureEnds.ResetPricedCounters();
        StructureEnds.ShortFlightsPastMost = 0;
        StructureEnds.ShortFlightTicks = 0;
        m_viaductsLaid = m_underDeckRefused = m_viaductsRefusedAtEnds = m_crossingsUnmetSearchedRound = m_bridgeEndsUnmet = m_endEarthworks = m_endPads = m_endShared = m_endStands = m_endSteps = m_endFlat = m_endOneStep = m_endMoreSteps = m_endUp = m_pairsStepped = m_pairsFlush = m_pairsOneSided = 0;
    }

    internal static void ResetData()
    {
        // A staged island being built is drained before anything here is cleared, and the staged session ends with the network
        // it builds on (a terminal end: unload, a new run, a fault), its prepared session let go of.
        StagedIslands.End();
        ResetGenerationCounters();
        ResetDoors();
        ResetReverseLeg();
        PlacedLocations.ForgetLanded();
        RoadOwners.Clear();
        OnReset?.Invoke();
        ManualRoads.Reset();
        LocationLevelling.ResetPlacements?.Invoke();
        m_roadsGenerated = false;
        m_locationsReady = false;
        m_roadsLoadedFromZDO = false;
        m_networkDirty = false;
        m_networkReceived = false;
        m_kitsChosen = false;
        ReleasePathfinders();
        RoadLocationProtection.Reset();
        m_roadStartPoints.Clear();
        lock (m_recordGate) { m_startTags.Clear(); m_stagedStarts.Clear(); }
        m_roadCrossings.Clear();
        StairStructures.Reset();
        WalkOn.Reset();
        RoadJunctionFillet.Reset();
        LocationWaysIn.Reset();
        BuiltBridges.Reset();
        ForgetViaducts();
        RoadStairRuns.ResetCache();
        StructurePlans.Reset();
        VegetationClearing.Reset();
        RoadSpatialGrid.Clear();
    }

    private static void LogGenerationStats(int roadsGenerated, TimeSpan elapsed)
    {
        var log = Log;

        log.LogDebug("=== Road Generation Summary ===");
        log.LogDebug($"  Roads generated: {roadsGenerated}");
        log.LogDebug($"  Stored road-point records: {RoadSpatialGrid.StoredPointRecords}");
        log.LogDebug($"  Committed planned-path length: {RoadSpatialGrid.Statistics.LengthText()}");
        log.LogDebug($"  Grid cells with roads: {RoadSpatialGrid.GridCellsWithRoads}");

        if (roadsGenerated > 0)
        {
            log.LogDebug($"  Avg stored records/road: {RoadSpatialGrid.StoredPointRecords / (float)roadsGenerated:F0}");
            log.LogDebug($"  Avg committed length/road: {RoadSpatialGrid.Statistics.LengthText(divisor:roadsGenerated)}");
        }

        SearchStats.Say($"  Generation time: {elapsed.TotalSeconds:F2}s");
        foreach (string cacheLine in GenerationCaches.Report()) log.LogDebug(cacheLine);
        log.LogDebug($"  Road width: {RoadConstants.RoadWidth}m");
        log.LogDebug($"  Max grade: {RoadGrade.Configured.ToString("P0")}");
        log.LogDebug($"  Destinations dropped: {m_roadsWithNoRoute} with no route, {m_roadsRefusedForGrade} refused when the profile was planned (grade, turn room, footprint or water)");
        log.LogDebug($"  Steepest road built: {RoadGrade.SteepestPlanned:P1}");
        log.LogDebug("===============================");
    }

    /// <summary>
    /// Trims a path so it stops at the exterior radius of both endpoints.
    /// </summary>
    private static List<Vector2>? TrimPathToRadii(List<Vector2> path, Vector2 startCenter, float startRadius, Vector2 endCenter, float endRadius)
    {
        if (path == null || path.Count < 2)
            return null;

        int startIndex = 0;
        float startRadiusSq = startRadius * startRadius;
        for (int i = 0; i < path.Count; i++)
        {
            if ((path[i] - startCenter).sqrMagnitude > startRadiusSq)
            {
                startIndex = i;
                break;
            }
        }

        int endIndex = path.Count - 1;
        float endRadiusSq = endRadius * endRadius;
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if ((path[i] - endCenter).sqrMagnitude > endRadiusSq)
            {
                endIndex = i;
                break;
            }
        }

        if (endIndex <= startIndex)
            return null;

        var trimmedPath = new List<Vector2>();

        if (startIndex > 0 && startIndex < path.Count)
        {
            Vector2 edgePoint = CalculateRadiusIntersection(path[startIndex], startCenter, startRadius);
            trimmedPath.Add(edgePoint);
        }

        for (int i = startIndex; i <= endIndex; i++)
        {
            trimmedPath.Add(path[i]);
        }

        if (endIndex < path.Count - 1 && endIndex >= 0)
        {
            Vector2 edgePoint = CalculateRadiusIntersection(path[endIndex], endCenter, endRadius);
            trimmedPath.Add(edgePoint);
        }

        return trimmedPath.Count >= 2 ? trimmedPath : null;
    }

    /// <summary>
    /// Calculates the point on the radius circle in the direction from center to the given point.
    /// </summary>
    private static Vector2 CalculateRadiusIntersection(Vector2 outsidePoint, Vector2 center, float radius)
    {
        Vector2 direction = (outsidePoint - center).normalized;
        return center + direction * radius;
    }

    #endregion

    #region Persistence

    /// <summary>
    /// Unique prefab name for our metadata ZDO. Must not conflict with any game prefabs.
    /// This is public so Plugin.cs can register the prefab with Jotunn.
    /// </summary>
    public const string MetadataPrefabName = RoadNetworkPersistence.MetadataPrefabName;

    /// <summary>
    /// Save the entire road network to a dedicated ZDO for persistence across world reloads.
    /// Call this on world save.
    /// </summary>
    public static void SaveGlobalRoadData()
    {
        if (IsGenerating || !RoadLifecycleManager.HoldsTheNetwork) return;
        if (!m_networkDirty)
        {
            Log.LogDebug("[SAVE] No roads generated or appended, skipping global save");
            return;
        }
        RoadNetworkPersistence.SaveGlobalRoadData(GetRoadStartPoints(), CrossingsSnapshot(), StructurePlans.SpawnedZones);
    }

    /// <summary>
    /// Save only which zones have their bridge pieces (bridges prototype).
    /// For a session whose network was loaded, not generated: the network
    /// itself is unchanged, but zones spawned this session must be
    /// remembered, or a bridge whose pieces were all destroyed comes back.
    /// </summary>
    public static void SaveBridgeZones()
    {
        if (IsGenerating) return;
        if (!RoadLifecycleManager.WritesTheNetwork)
            return;
        // The crossings too once a kit was chosen (whether they may be rewritten is the persistence's to say).
        RoadNetworkPersistence.SaveBridgeZones(StructurePlans.SpawnedZones, m_kitsChosen ? CrossingsSnapshot() : null);
    }

    /// <summary>Whether a crossing's kit was chosen this session (<see cref="ChooseKitsAsBuilt"/>): the crossings are saved
    /// with the zones that have their pieces.</summary>
    private static bool m_kitsChosen;

    /// <summary>
    /// The kits of the bridges these pieces belong to chosen as the server builds them (BridgeStructures.ChooseKits), on
    /// the network's records, and saved at the next save: a bridge built keeps its kit, one not built yet takes its kit
    /// from the kits installed when it is.
    /// </summary>
    internal static void ChooseKitsAsBuilt(IEnumerable<StructurePiece> pieces, RoadRules rules)
    {
        if (WorldGenerator.instance is not WorldGenerator world) return;
        lock (m_recordGate)
            if (BridgeStructures.ChooseKits(pieces, world, Visible(m_roadCrossings, CrossIslandReads.Capture()), rules)) m_kitsChosen = true;
    }

    /// <summary>The natural ground locations placed before their roads are made ready on (<see cref="PlacedLocations.Prepare"/>), at
    /// a generation and at a load alike.</summary>
    private static Func<float, float, float> LevellingGround(WorldGenerator world) => (x, z) => NaturalGround.ForLevelling(x, z, world);

    /// <summary>
    /// Try to load the entire road network from persisted ZDO.
    /// Call this on world load before road generation would trigger.
    /// </summary>
    /// <returns>True if road data was found and loaded</returns>
    public static bool TryLoadGlobalRoadData()
    {
        if (IsGenerating || RoadLifecycleManager.LoadingNetwork) return false;
        var bridgeZones = new HashSet<Vector2s>();
        bool loaded = RoadNetworkPersistence.TryLoadGlobalRoadData(m_roadStartPoints, m_roadCrossings, bridgeZones, supports: false);
        if (!loaded) return false;
        UseReadNetwork(bridgeZones, RoadRules.OfNetwork); // after the read: the record saved with it
        using (StairStructures.DressedOnce()) // on the locations' ground, as they are planned on
            StairStructures.RefreshSupportCells(WorldGenerator.instance, RoadRules.OfNetwork);
        return true;
    }

    /// <summary><see cref="TryLoadGlobalRoadData()"/> as a preparation's steps, for a load with a screen to show it on
    /// (RoadLifecycleManager.LoadingNetwork, which holds the world meanwhile): the same network, with its structure plans made too,
    /// so nothing is left to make in the first frame that reads them. <paramref name="read"/> is told whether a network was read.</summary>
    internal static IEnumerable<bool> LoadSteps(RoadPreparation preparation, Action<bool> read)
    {
        preparation.BeginStage("Reading the saved roads"); yield return true;
        var bridgeZones = new HashSet<Vector2s>();
        if (!RoadNetworkPersistence.TryLoadGlobalRoadData(m_roadStartPoints, m_roadCrossings, bridgeZones, supports: false)) { read(false); yield break; }
        RoadRules rules = RoadRules.OfNetwork; // after the read: the record saved with it
        WorldGenerator? world = WorldGenerator.instance;
        // The world's location prefabs, read on this thread alone, one a step.
        if (LocationLevelling.PrimeFootprints != null)
            foreach (var step in RoadPreparation.Own(LocationLevelling.PrimeFootprints(preparation))) yield return step;
        foreach (var step in RoadPreparation.Own(UseReadNetworkSteps(preparation, bridgeZones, rules))) yield return step;
        // On the locations' ground, as they are planned on: each staircase is dressed once for its supports and its pieces.
        using IDisposable once = StairStructures.DressedOnce();
        foreach (var step in RoadPreparation.Own(StairStructures.RefreshSupportSteps(preparation, world, rules))) yield return step;
        if (world != null)
            foreach (var step in RoadPreparation.Own(StructurePlans.PlanSteps(preparation, world))) yield return step;
        read(true);
    }

    /// <summary>Everything read of a saved network so far is forgotten, the world's locations as ready as they were: its load was
    /// dropped or could not be ended (RoadLifecycleManager.LoadingNetwork). The save keeps it.</summary>
    internal static void ForgetLoad()
    {
        bool locationsReady = m_locationsReady;
        ResetData();
        PlacedLocations.Reset();
        m_locationsReady = locationsReady;
    }

    /// <summary>
    /// A client: read the network the server sent (<paramref name="records"/>, RoadNetworkSync) through the one reader
    /// (RoadNetworkPersistence.TryLoadReceived), in place of whatever this client held. True when it was read; refused, this
    /// client holds no network (never one it generates: a client generates none, RoadLifecycleManager.HoldsTheNetwork).
    /// </summary>
    internal static bool LoadReceivedNetwork(IReadOnlyDictionary<int, byte[]> records)
    {
        if (RoadLifecycleManager.HoldsTheNetwork || IsGenerating) return false;
        ForgetReceivedNetwork();
        var bridgeZones = new HashSet<Vector2s>();
        if (!RoadNetworkPersistence.TryLoadReceived(records, m_roadStartPoints, m_roadCrossings, bridgeZones))
        {
            ForgetReceivedNetwork();
            return false;
        }
        UseReadNetwork(bridgeZones, RoadRules.OfNetwork); // after the read: the record saved with it
        m_networkReceived = true;
        return true;
    }

    /// <summary>The server: the records a client is sent (RoadNetworkPersistence.SentRecords), of the network in memory.</summary>
    internal static List<(string name, byte[] bytes)> SentRecords()
    {
        var records = new List<(string name, byte[] bytes)>();
        var starts = GetRoadStartPoints();
        foreach (var (name, key) in RoadNetworkPersistence.SentRecords)
            if (RoadNetworkPersistence.CurrentRecord(key, starts) is byte[] bytes) records.Add((name, bytes));
        return records;
    }

    /// <summary>A client: the server's network is gone (a generation started there) or its package was refused: none here.</summary>
    internal static void ForgetReceivedNetwork()
    {
        if (RoadLifecycleManager.HoldsTheNetwork) return;
        // The world's locations are as ready as they were: only the network goes.
        bool locationsReady = m_locationsReady;
        ResetData();
        m_locationsReady = locationsReady;
    }

    /// <summary>What a network read (saved, or received) needs in memory before anything reads it, in one go.</summary>
    private static void UseReadNetwork(HashSet<Vector2s> bridgeZones, RoadRules rules)
    {
        using var preparation = new RoadPreparation(p => UseReadNetworkSteps(p, bridgeZones, rules));
        preparation.Drain();
    }

    /// <summary><see cref="UseReadNetwork"/> as a preparation's steps.</summary>
    private static IEnumerable<bool> UseReadNetworkSteps(RoadPreparation preparation, HashSet<Vector2s> bridgeZones, RoadRules rules)
    {
        // Every natural height read is kept while the network is made ready, as in a generation (BiomeBlendedHeight.BeginHeights).
        WorldGenerator? world = WorldGenerator.instance;
        BiomeBlendedHeight.HeightsWindow? heights = world != null ? BiomeBlendedHeight.BeginHeights(world) : null;
        try
        {
            // The locations placed before the roads ready again, on the ground the generation made them ready on: a staircase
            // whose first zone is built this session is dressed as it would have been in the session that generated it.
            if (world != null)
                foreach (var step in RoadPreparation.Own(PlacedLocations.PrepareSteps(LevellingGround(world), preparation, GenerationWorld, rules, sideBySide: true))) yield return step;
            // A saved destination the world no longer has where the network expects it (moved by ClearNonPlacedLocations, or
            // removed) is only logged, each time a saved network is read: its road stays as saved.
            if (RoadLifecycleManager.HoldsTheNetwork && SeededLocationTurn.SayMissing(PlacedLocations.Records) is string missing)
                Log.LogWarning(missing);
            if (world == null && PlacedLocations.Count > 0)
                Log.LogWarning($"[LOAD] {PlacedLocations.Count} location(s) placed before their roads not made ready: no world generator yet; their staircases are dressed on the natural ground");
            // Before anything may write: which zones this network must leave alone. Only on the peer that holds the network:
            // a client writes nothing, and reads only the package (the metadata ZDO it happens to see is not the server's).
            if (RoadLifecycleManager.HoldsTheNetwork)
                NetworkCutoff.UseLoadedNetwork(RoadSpatialGrid.RoadNetworkVersion, RoadNetworkPersistence.LoadZonesWithNetwork());
            foreach (var step in RoadPreparation.Own(UseReadStructures(bridgeZones, rules, preparation))) yield return step;
        }
        finally { if (heights != null) BiomeBlendedHeight.EndHeights(heights); }
    }

    /// <summary>What a read network's structures need in memory: a load's (<see cref="UseReadNetwork"/>) and a kept network's
    /// (<see cref="KeepNetworkOff"/>). With <paramref name="sideBySide"/> its decks are measured on several threads.</summary>
    private static IEnumerable<bool> UseReadStructures(HashSet<Vector2s> bridgeZones, RoadRules rules, RoadPreparation? sideBySide = null)
    {
        // Zones whose pieces stand keep them, whatever layout made them.
        StructurePlans.MarkSpawned(bridgeZones);
        // What later roads (a manual one, an island built after) keep clear of the read network's viaducts, as the session that
        // laid them did: their ends and clearance, their decks and the cells under them, measured under the reader's tag.
        ForgetViaducts();
        return KeepClearOfViaductsSteps(m_roadCrossings, rules, sideBySide);
    }

    /// <summary>
    /// A loaded network kept apart from the islands a resumed staged queue builds on it: every record of it tagged
    /// <see cref="CrossIslandReads.Kept"/> by the one forgetting (<see cref="ForgetNetworkOn"/>, nothing taken), and what later
    /// roads keep clear of its decks (<see cref="UseReadStructures"/>, measured as the network loaded and unchanged since: nothing
    /// adds a road while the queue is prepared, <see cref="StagedIslands.Holds"/>) tagged so too. Neither the decks nor the
    /// staircases nor the structure plans are made again: the game plays meanwhile, and solving them takes seconds. A load leaves
    /// its records untagged, which every island worker reads; tagged, they are another island's work to the resumed islands, as the
    /// published islands were to them in the session that began the queue. Main thread, no worker running.
    /// </summary>
    private static void KeepLoadedNetworkApart()
    {
        ForgetNetworkOn(_ => false, _ => false, _ => false, CrossIslandReads.Kept, nothingGoes: true);
        RoadSpatialGrid.ResumeLaying();
        lock (m_laidDecks) for (int i = 0; i < m_laidDecks.Count; i++) m_laidDecks[i] = m_laidDecks[i] with { Island = CrossIslandReads.Kept };
        DvergrViaduct.RetagStanding(CrossIslandReads.Kept);
        // Every reader's view of the structures changed: 0, the whole network's.
        StairKeepOut.PartsChanged(0);
        IslandNetworkChanged();
    }

    /// <summary>
    /// An island set's regeneration that keeps the rest of the network (<see cref="IslandSet.KeepTheRest"/>;
    /// road_regen_islands): the network the run replaces, read back through the one reader from where the run wrote it
    /// (RoadLifecycleManager.BeginForOperator, as BringBackOldNetwork reads it), less everything on <paramref name="rebuilt"/>:
    /// their road points and laid roads, start points, arrivals, crossings, pitches, staircases, walk-on corridors,
    /// placed Locations, bridge zones and pieces owed. The rest is another island's work to the islands built now
    /// (<see cref="CrossIslandReads.Kept"/>): they are built as a generation of them alone builds them, and the network they
    /// publish is the kept one with theirs. A built bridge or staircase is never on them: an island with a generated zone is
    /// kept (IslandRegenPlan.Classify). After ResetData; steps of the run's <paramref name="preparation"/>, its kept decks measured
    /// one a step (<see cref="KeepClearOfViaductsSteps"/>), refused when the network could not be read back.
    /// </summary>
    private static IEnumerable<bool> KeepNetworkOff(IReadOnlyList<Island> rebuilt, RoadRules rules, RoadPreparation preparation)
    {
        preparation.BeginStage("Keeping the other islands' roads"); yield return true;
        var bridgeZones = new HashSet<Vector2s>();
        if (!RoadNetworkPersistence.TryLoadGlobalRoadData(m_roadStartPoints, m_roadCrossings, bridgeZones))
        {
            preparation.Refuse("The road network to keep could not be read back");
            yield break;
        }
        Func<Vector2, bool> on = OnAny(rebuilt);
        var (points, starts, crossings, stairs) = ForgetNetworkOn(_ => false, on, on, CrossIslandReads.Kept);
        PlacedLocations.ForgetOn(on);
        bridgeZones.RemoveWhere(zone => on(new Vector2(ZoneSystem.GetZonePos(zone).x, ZoneSystem.GetZonePos(zone).z)));
        yield return true;
        using (IEnumerator<bool> decks = CrossIslandReads.On(CrossIslandReads.Kept, () => UseReadStructures(bridgeZones, rules)).GetEnumerator())
            while (CrossIslandReads.On(CrossIslandReads.Kept, decks.MoveNext)) yield return true;
        Log.LogInfo($"Kept the road network off the {rebuilt.Count} island(s) built again: dropped {points} stored record(s), {starts} road(s), {crossings} crossing(s), {stairs} staircase(s) on them; kept {m_roadStartPoints.Count} road(s), {m_roadCrossings.Count} crossing(s), {StairStructures.Runs.Count} staircase(s)");
    }

    /// <summary>Whether a point stands on any of <paramref name="islands"/>.</summary>
    private static Func<Vector2, bool> OnAny(IReadOnlyList<Island> islands) =>
        p => { foreach (Island island in islands) if (island.ContainsPoint(p.x, p.y)) return true; return false; };

    /// <summary>
    /// Some islands' share of the network is gone, every store judged by one rule made once
    /// (<see cref="RoadSpatialGrid.Going"/>): a road's records go by the island worker that recorded them when
    /// <paramref name="byTag"/> picks its tag (<see cref="CrossIslandReads.Tag"/>: a generation's failed islands, whose fords,
    /// bridges and shore points stand off their land); a laid road goes by that tag or a point on the islands' land
    /// (<paramref name="byPlace"/>, a network read back, untagged), never by anything else; and a record at a point (a road point,
    /// a start, a crossing's bank, a pitch's middle, a staircase's end, a cell roads climbed on) goes when it
    /// stands on that land or, where no kept road's line is as near, with its gone road's line or over the water of a crossing
    /// gone by its banks (a road wide along its span, bank to bank: a ford's points, a bridge's, a staircase or pitch off its
    /// deck); what is kept by location goes by <paramref name="locationsOn"/> (the islands' land): arrivals, walk-on corridors and
    /// pieces owed. What is left is tagged <paramref name="retag"/> when given (<see cref="KeepNetworkOff"/>: a kept network,
    /// its stand-offs measured again), or keeps its tags (<see cref="LeaveOutFailedIslands"/>). With <paramref name="nothingGoes"/>
    /// (<see cref="KeepLoadedNetworkApart"/>: every predicate false) the points, laid roads and staircases are only tagged, and
    /// nothing of them or of the structure plans is made again; with <paramref name="neverShown"/> what goes was never shown
    /// (StairStructures.ForgetOn): it goes by its tag alone, in place, so other islands may be being built meanwhile: every store
    /// takes it out under the lock, or cell by cell in the way, its writers add by, and moves nothing of another island's that its
    /// worker holds. The one forgetting of the network
    /// on some islands; main thread, otherwise no island worker running. How many stored point records, roads, crossings and staircases
    /// went.
    /// </summary>
    private static (int points, int starts, int crossings, int stairs) ForgetNetworkOn(Func<int, bool> byTag, Func<Vector2, bool> byPlace,
        Func<Vector2, bool> locationsOn, int? retag, bool nothingGoes = false, bool neverShown = false)
    {
        int starts, crossings;
        var going = nothingGoes ? RoadSpatialGrid.Going.Nothing : neverShown ? RoadSpatialGrid.Going.Hidden(byTag) : new RoadSpatialGrid.Going(byTag, byPlace);
        // A record standing at a point reaches half a road round it (a bank, a start, a pitch's middle, a staircase's end).
        const float reach = RoadConstants.RoadWidth * 0.5f;
        bool Takes(Vector2 p) => going.Takes(p, reach);
        // A crossing goes by its island's tag or a bank the rule takes (on the land, or its gone road's end: a bank moved off its
        // path cell, a ford's bank in the band over the shallow line, whose nearest island cell is water); what stands over its
        // water goes with it.
        var spans = new List<(Vector2 from, Vector2 to)>();
        lock (m_recordGate)
        {
            crossings = m_roadCrossings.RemoveAll(c =>
            {
                if (byTag(c.Island)) return true;
                if (!Takes(c.FromBank) && !Takes(c.ToBank)) return false;
                spans.Add((c.FromBank, c.ToBank));
                return true;
            });
            if (retag is int kept) foreach (RoadCrossing c in m_roadCrossings) c.Island = kept;
        }
        going.SpansGone(spans);
        int points = RoadSpatialGrid.ForgetOn(going, retag);
        lock (m_recordGate)
        {
            bool StartGoes((Vector2 position, string label) s) =>
                Takes(s.position) || (m_startTags.TryGetValue(s, out int tag) && byTag(tag));
            var gone = m_roadStartPoints.Where(StartGoes).ToList();
            foreach (var s in gone) m_startTags.Remove(s);
            starts = m_roadStartPoints.RemoveAll(gone.Contains);
            if (retag != null) m_startTags.Clear();
            foreach (int hidden in m_stagedStarts.Keys.Where(byTag).ToList()) m_stagedStarts.Remove(hidden);
        }
        ForgetReachedOn(locationsOn, everyStandOff: retag != null);
        m_offLevel.Forget(byTag);
        m_customLocations.Forget(byTag);
        m_standOffRadius.Forget(byTag);
        m_entryStairsFailed.Forget(byTag);
        m_entryStairsTried.Forget(byTag);
        PlacedLocations.ForgetStaged(byTag);
        foreach (int hidden in s_stagedDoors.Keys) if (byTag(hidden)) s_stagedDoors.TryRemove(hidden, out _);
        RoadPitches.ForgetOn(byTag, Takes, retag);
        RoadJunctionFillet.ForgetOn(byTag, Takes, retag);
        // Where nothing goes the staircases stand as they did, and the structure plans with them.
        int stairs = 0;
        if (nothingGoes && retag is int only) StairStructures.Retag(only);
        else stairs = StairStructures.ForgetOn(byTag, Takes, retag, neverShown);
        WalkOn.ForgetOn(locationsOn);
        WalkOn.ForgetStaged(byTag);
        LocationWaysIn.ForgetStaged(byTag);
        StructureAppendQueue.Forget(StructureAppendQueue.Zones.Where(zone => locationsOn(new Vector2(ZoneSystem.GetZonePos(zone).x, ZoneSystem.GetZonePos(zone).z))).ToList());
        return (points, starts, crossings, stairs);
    }

    /// <summary>
    /// An island hidden while it builds (CrossIslandReads.Hide), forgotten by its tag and its land (<paramref name="onLand"/>):
    /// a background island cancelled or failed. Everything it committed leaves every store by the one forgetting
    /// (<see cref="ForgetNetworkOn"/> by tag alone), and what it staged for its show is dropped, its counts too (<see cref="TakeBackCounts"/>); the published network is left
    /// as it was. With <paramref name="folded"/>, its publish (<see cref="PublishStagedIsland"/>) had begun joining it to the
    /// published stores and failed before it joined the grid, shown or not: what the folds made untagged or merged goes as a
    /// failed island's does (<see cref="LeaveOutFailedIslands"/>: its landings and ways in, by its land), its counts are taken
    /// back, and the held ground and the structure plans are made again from what is left: then no other island may be being built.
    /// Main thread, its worker drained, before CrossIslandReads.Discard.
    /// </summary>
    internal static void ForgetStagedIsland(int tag, Func<Vector2, bool> onLand, bool folded = false) =>
        ForgetStagedIslands(new[] { (tag, onLand, folded) });

    /// <summary><see cref="ForgetStagedIsland"/> of several islands at once, in one pass over every store.</summary>
    internal static void ForgetStagedIslands(IReadOnlyList<(int tag, Func<Vector2, bool> onLand, bool folded)> islands)
    {
        foreach (var (tag, _, folded) in islands)
            if (!folded && !CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not hidden: only an island built out of sight is forgotten so");
        var tags = new HashSet<int>(islands.Select(i => i.tag));
        ForgetNetworkOn(tags.Contains, _ => false, p => islands.Any(i => i.onLand(p)), null, neverShown: !islands.Any(i => i.folded));
        // What later roads keep clear of: its viaducts and decks alone go, the rest as they are (no whole rebuild, no public
        // revision: its parts were its own, StairKeepOut.PartsChanged).
        foreach (int tag in tags)
        {
            TakeBackCounts(tag);
            DvergrViaduct.ForgetIsland(tag);
        }
        lock (m_laidDecks) m_laidDecks.RemoveAll(d => tags.Contains(d.Island));
        foreach (int tag in tags) StairKeepOut.PartsChanged(tag);
        if (!islands.Any(i => i.folded)) return;
        bool OnAFoldedOne(Vector2 p) => islands.Any(i => i.folded && i.onLand(p));
        LocationWaysIn.ForgetOn(OnAFoldedOne);
        PlacedLocations.ForgetLandedOn(OnAFoldedOne);
        StructureGround.Rebuild();
        StructurePlans.InvalidatePlans();
    }

    /// <summary>
    /// A whole-world generation's islands that failed (<see cref="GenerationWork.FailedIslands"/>: a fault outside a road's own
    /// handler ended the island) leave nothing in the network the other islands publish: everything on their land goes
    /// (<see cref="ForgetNetworkOn"/>), with the roads arriving at their locations and the locations landed on, and what later roads
    /// keep clear of is made again from the crossings left (as a loaded network's is, <see cref="UseReadStructures"/>). Each is
    /// said as a warning naming the island and that road_regen_islands builds it again (<see cref="GenerationWork.FailedText"/>,
    /// which an operator is told too). As the generation completes, on the main thread, every worker stopped.
    /// </summary>
    private static void LeaveOutFailedIslands(GenerationWork work, RoadRules rules)
    {
        // The run's islands alone: one left for later that failed while the run built (a staged first load's queue builds them
        // beside it) is the queue's (StagedIslands.Finish).
        var failed = work.FailedIslands.Where(f => !work.Later.Contains(f.number - 1)).OrderBy(f => f.number).ToList();
        if (failed.Count == 0) return;
        // Forgetting replaces whole the stores the islands built beside the run write (ForgetNetworkOn): those are let go of
        // first, kept waiting with their checkpoints, and started again once the network is published.
        StagedIslands.Drain();
        Func<Vector2, bool> on = OnAny(failed.Select(f => f.island).ToList());
        var tags = new HashSet<int>(failed.Select(f => f.number));
        var (points, starts, crossings, stairs) = ForgetNetworkOn(tags.Contains, _ => false, on, null);
        foreach (int tag in tags) TakeBackCounts(tag);
        LocationWaysIn.ForgetOn(on);
        PlacedLocations.ForgetLandedOn(on);
        ForgetViaducts();
        KeepClearOfViaducts(m_roadCrossings, rules);
        var lines = new List<string>();
        foreach (var (number, island, error) in failed)
        {
            lines.Add(FailedIslandLine(work, number, island, error));
            Log.LogWarning(lines[lines.Count - 1] + $"\n{error}");
        }
        work.FailedText = string.Join("\n", lines);
        Log.LogInfo($"Left out {failed.Count} failed island(s): dropped {points} stored record(s), {starts} road(s), {crossings} crossing(s), {stairs} staircase(s) on them");
    }

    /// <summary>What is said of island <paramref name="island"/> (number <paramref name="number"/> in the chosen order) that failed
    /// while its roads were built: it has no roads, the others are kept, and where road_regen_islands builds it again. A run's
    /// failed islands (<see cref="LeaveOutFailedIslands"/>) and one staged generation built after it alike.</summary>
    internal static string FailedIslandLine(GenerationWork work, int number, Island island, Exception error)
    {
        Vector2 at = island.Cells.Count > 0 ? island.CellToWorld(island.Cells[0]) : island.Center;
        return $"Island {island.Id} (number {number} of the {work.Islands.Count} built) failed while its roads were built and has no roads; the other islands' roads are kept. " +
            FormattableString.Invariant($"While none of its zones is explored, road_regen_islands {at.x:F0} {at.y:F0} builds it again. ") +
            $"Cause: {error.GetBaseException().Message}";
    }

    /// <summary>
    /// Save which zones were generated with this network in place
    /// (NetworkCutoff), so the next session knows which zones it may write.
    /// </summary>
    public static void SaveNetworkCutoff()
    {
        if (IsGenerating || !RoadLifecycleManager.WritesTheNetwork || ZoneSystem.instance == null) return;
        byte[]? record = NetworkCutoff.Record(RoadSpatialGrid.RoadNetworkVersion, ZoneSystem.instance.m_generatedZones);
        if (record != null) RoadNetworkPersistence.SaveZonesWithNetwork(record);
    }

    /// <summary>
    /// Save which zones' vegetation matches the network (VegetationClearing),
    /// so a zone is cleared once per network and not again on every start.
    /// </summary>
    public static void SaveClearedZones()
    {
        if (IsGenerating) return;
        // Written as it is: an append moved it as it was published (VegetationClearing.AppendPublished), and a record
        // still of another network is not this one's to write.
        if (!RoadLifecycleManager.WritesTheNetwork || VegetationClearing.Version == 0 ||
            VegetationClearing.Version != RoadSpatialGrid.RoadNetworkVersion)
            return;
        RoadNetworkPersistence.SaveClearedZones(VegetationClearing.Version, VegetationClearing.ClearedZones, VegetationClearing.ClearedThrough);
    }

    #endregion
}
