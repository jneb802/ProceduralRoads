using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one answer to "may the mod write into this zone on its own?".
///
/// Zones players explored before this network reached them (every zone of a
/// 1.4.x world, zones generated without the mod, the explored part of a world
/// whose network is generated now) are left exactly as they are by every
/// automatic writer: no terrain, paint, clearing or bridge pieces.
///
/// The record is the set of zones generated with this network in place, saved
/// with its version. At load, a generated zone outside that record is excluded;
/// no record, or one for another network, excludes every generated zone.
///
/// A manual road (road_mark, road_path, road_connect) may write them; the
/// explored zones it writes become the network's (see Admit).
///
/// A new network may include the explored land instead
/// (ExistingWorldRoads.IncludeExplored, see Next.IncludeExplored: the first load's
/// answer, or road_generate and road_regen_islands told so): then only the
/// explored zones players built in or dug are left as they are.
///
/// A new network over a world that has had one takes the previous network's
/// own zones with it (Owned: what its record holds, the zones generated with it
/// in place or admitted), except the zones players built in or dug
/// (Next.CarryForward), so the terrain, paint and clearing still owed there finish.
///
/// The set is captured once, as a network's generation begins (BeginNewNetwork,
/// before it chooses its destinations and places any of them), and the network
/// is published with that very set (UseNewNetwork). An automatic network plans
/// round the same set its writers leave alone (Avoids): its destinations, its
/// search and every stage that moves its line after.
/// </summary>
public static class NetworkCutoff
{
    private const int RecordFormat = 1;

    /// <summary>
    /// The world (its ZoneSystem) everything below belongs to. A fact about
    /// one world is never applied to another, whatever order the game tears
    /// one down and brings the next up in.
    /// </summary>
    private static object? s_world;

    /// <summary>The zones the save said were generated when this world was loaded; null until known.</summary>
    private static HashSet<Vector2s>? s_generatedAtLoad;

    /// <summary>The zones automatic writers leave alone, for the network in memory. Replaced whole on every change: workers read it, each
    /// question from the one set it took.</summary>
    private static volatile HashSet<Vector2s> s_excluded = new();

    /// <summary>Whether this world has had a network in place this session.</summary>
    private static bool s_hadNetwork;

    /// <summary>Whether the network being generated includes the explored land (<see cref="Next.IncludeExplored"/>; what it is
    /// told as it is published).</summary>
    private static bool s_overExplored;

    /// <summary>How many of the previous network's own zones the network being generated took with it (what it is told as
    /// it is published).</summary>
    private static int s_carried;

    /// <summary>
    /// What the road being planned goes round (<see cref="Avoids"/>). Replaced whole, never changed in place: the
    /// search's workers read it while it is set.
    /// </summary>
    private sealed class Planning
    {
        internal static readonly Planning None = new(new HashSet<Vector2s>(), 0f, false);
        /// <summary>The zones it goes round.</summary>
        internal readonly HashSet<Vector2s> Zones;
        /// <summary>How far, in metres, a road's centreline keeps from them: the writer's reach (RoadSpatialGrid.ZoneReach), so
        /// its levelling and paint stay out too; 0 for nothing to go round.</summary>
        internal readonly float Margin;
        /// <summary>Whether the zones a road starts and ends in are exempt: a manual road's own marks
        /// (<see cref="AvoidWhilePlanning"/>). An automatic network's are not: it chooses no destination in them.</summary>
        internal readonly bool EndsExempt;
        internal Planning(HashSet<Vector2s> zones, float margin, bool endsExempt) { Zones = zones; Margin = margin; EndsExempt = endsExempt; }
    }

    private static volatile Planning s_planning = Planning.None;
    /// <summary>Count of active thread-scoped planning overrides (<see cref="AvoidWhilePlanning"/>); 0 on the fast path.</summary>
    private static volatile int s_threadOverridesActive;
    /// <summary>Per-thread planning override installed by <see cref="AvoidWhilePlanning"/> so concurrent preview, verify, and staged workers never interfere.</summary>
    [ThreadStatic] private static Planning? t_planningOverride;

    private static Planning ActivePlanning =>
        s_threadOverridesActive > 0 && t_planningOverride is { } ov ? ov : s_planning;

    /// <summary>
    /// How far, in metres, a road fades in from the edge of a zone left as it is. At that edge the
    /// road changes nothing; this far from it the road is laid in full.
    /// </summary>
    public const float SeamFadeDistance = 16f;

    private static bool Current => s_world != null && ReferenceEquals(s_world, ZoneSystem.instance);

    /// <summary>Whether automatic writers must leave this zone exactly as it is. The one owner of which zones the mod may write (docs/OWNERS.md).</summary>
    public static bool Excludes(Vector2s zone) => Current && s_excluded.Contains(zone);

    /// <summary>How many zones are excluded (logs and tests).</summary>
    public static int ExcludedCount => Current ? s_excluded.Count : 0;

    /// <summary>
    /// Whether the road being planned goes round this zone rather than through it. An automatic network's: every zone
    /// its writers leave alone (<see cref="Excludes"/>, captured at <see cref="BeginNewNetwork"/>). A manual road's: the
    /// zones players changed that it was not asked into (<see cref="AvoidWhilePlanning"/>). Safe from the search's workers.
    /// The one owner of which zones the mod may write (docs/OWNERS.md).
    /// </summary>
    public static bool Avoids(Vector2s zone)
    {
        HashSet<Vector2s> avoided = ActivePlanning.Zones;
        return avoided.Count > 0 && avoided.Contains(zone);
    }

    /// <summary><see cref="Avoids(Vector2s)"/> for the zone a point is in: a destination there is not chosen.</summary>
    public static bool Avoids(Vector3 point) => Avoids(ZoneSystem.GetZone(point));

    /// <summary>Whether the network being planned goes round any zone (<see cref="Avoids"/>).</summary>
    public static bool AvoidsAny => ActivePlanning.Zones.Count > 0;

    /// <summary>What the road being planned goes round, as one object: the network's own zones (<see cref="NetworkPlanning"/>, swapped whole on every change), or all a
    /// road planned outside generation goes round on this thread (<see cref="GoesRound"/>). What is remembered of a search is told apart by it.</summary>
    internal static object PlanningStamp => GoesRound.Now(s_planning);
    /// <summary><see cref="PlanningStamp"/> for an answer that holds for itself what it read of the keep-outs (RoadLocationProtection.LineRead).</summary>
    internal static object PlanningStampButKeepOuts => GoesRound.NowButKeepOuts(s_planning);
    internal static object NetworkPlanning => s_planning;

    /// <summary>
    /// The zones of <paramref name="written"/> (every zone a road's whole footprint writes, ManualRoads.ZonesReached) that the
    /// road being planned goes round (<see cref="Avoids"/>), in a stable order: none, or the road is not stored. The one final
    /// check of a road's footprint against protection, before anything of it is stored, for a generated road
    /// and a manual one, a road_connect's and an approach trial alike (RoadNetworkGenerator.WritesProtected, in the one list of
    /// refusals RoadNetworkGenerator.RoadRefusal), with no exemption: a manual
    /// road's own marks' zones are not among those it goes round. The one owner of which zones the mod may write (docs/OWNERS.md).
    /// </summary>
    public static List<Vector2s> Protected(IEnumerable<Vector2s> written)
    {
        HashSet<Vector2s> avoided = ActivePlanning.Zones;
        var protectedZones = new List<Vector2s>();
        if (avoided.Count == 0) return protectedZones;
        foreach (Vector2s zone in written)
            if (avoided.Contains(zone)) protectedZones.Add(zone);
        protectedZones.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return protectedZones;
    }

    /// <summary>Every zone a box from <paramref name="min"/> to <paramref name="max"/> (x, z) touches, its edges included, into
    /// <paramref name="into"/>: the zones a point's reach, a piece's body or a rock's bounds are in.</summary>
    internal static void ZonesOver(Vector2 min, Vector2 max, ISet<Vector2s> into)
    {
        Vector2s low = ZoneSystem.GetZone(new Vector3(min.x, 0f, min.y));
        Vector2s high = ZoneSystem.GetZone(new Vector3(max.x, 0f, max.y));
        for (int x = low.x; x <= high.x; x++)
            for (int y = low.y; y <= high.y; y++)
                into.Add(new Vector2s((short)x, (short)y));
    }

    /// <summary>Whether automatic writers leave any zone the box from <paramref name="min"/> to <paramref name="max"/> (x, z)
    /// touches as it is (<see cref="Excludes"/>): an object whose body reaches such a zone is left whole. Allocates nothing
    /// (asked per rock and per chunk by the rock pass): the zones <see cref="ZonesOver"/> lists, walked in place. But for the zones a
    /// manual road not built yet would open (<paramref name="opened"/>, see <see cref="Admit"/>).</summary>
    public static bool ExcludesAny(Vector2 min, Vector2 max, HashSet<Vector2s>? opened = null)
    {
        HashSet<Vector2s> excluded = s_excluded;
        if (!Current || excluded.Count == 0) return false;
        Vector2s low = ZoneSystem.GetZone(new Vector3(min.x, 0f, min.y));
        Vector2s high = ZoneSystem.GetZone(new Vector3(max.x, 0f, max.y));
        for (int x = low.x; x <= high.x; x++)
            for (int y = low.y; y <= high.y; y++)
                if (excluded.Contains(new Vector2s((short)x, (short)y)) && opened?.Contains(new Vector2s((short)x, (short)y)) != true) return true;
        return false;
    }

    /// <summary>
    /// Whether a stretch of road from <paramref name="a"/> to <paramref name="b"/> enters a zone the road being planned
    /// goes round (<see cref="Avoids"/>), or comes within the planning's margin of one (a square round each of its points,
    /// as far as the writer gathers a point, ManualRoads.ReachedBy): every point of the stretch, not samples along it, so
    /// the line the road is laid on (its legs) is never found in a zone the search kept it out of. For a manual road the
    /// zones it starts and ends in are exempt (<see cref="AvoidWhilePlanning"/>); an automatic network has no exemption.
    /// The one rule the search, its jumps (bridges, fords, viaducts) and every stage that moves the line after it
    /// (straightening, sway, corridor snap) share.
    /// </summary>
    public static bool AvoidsSegment(Vector2 a, Vector2 b, Vector2? start, Vector2? end)
    {
        Planning planning = ActivePlanning;
        HashSet<Vector2s> avoided = planning.Zones;
        if (avoided.Count == 0) return false;
        float margin = Mathf.Max(0f, planning.Margin);
        Vector2s? startZone = planning.EndsExempt && start.HasValue ? ZoneOf(start.Value) : null;
        Vector2s? endZone = planning.EndsExempt && end.HasValue ? ZoneOf(end.Value) : null;
        Vector2s low = ZoneOf(new Vector2(Mathf.Min(a.x, b.x) - margin, Mathf.Min(a.y, b.y) - margin));
        Vector2s high = ZoneOf(new Vector2(Mathf.Max(a.x, b.x) + margin, Mathf.Max(a.y, b.y) + margin));
        for (int x = low.x; x <= high.x; x++)
            for (int y = low.y; y <= high.y; y++)
            {
                var zone = new Vector2s((short)x, (short)y);
                if (!avoided.Contains(zone) || zone == startZone || zone == endZone) continue;
                // The zone's square grown by the margin: the stretch meets it where a point's square meets the zone.
                Vector3 centre = ZoneSystem.GetZonePos(zone);
                float half = RoadConstants.HalfZoneSize + margin;
                if (SegmentMeetsBox(a, b, new Vector2(centre.x - half, centre.z - half), new Vector2(centre.x + half, centre.z + half)))
                    return true;
            }
        return false;
    }

    /// <summary>Whether the segment from <paramref name="a"/> to <paramref name="b"/> has a point in the box from
    /// <paramref name="min"/> to <paramref name="max"/>, its edges included (the slab test).</summary>
    private static bool SegmentMeetsBox(Vector2 a, Vector2 b, Vector2 min, Vector2 max)
    {
        float enter = 0f, leave = 1f;
        return Slab(a.x, b.x - a.x, min.x, max.x, ref enter, ref leave) && Slab(a.y, b.y - a.y, min.y, max.y, ref enter, ref leave);
    }

    /// <summary>One axis of <see cref="SegmentMeetsBox"/>: narrows the segment's span inside the box to this axis's slab.</summary>
    private static bool Slab(float from, float step, float lo, float hi, ref float enter, ref float leave)
    {
        if (step == 0f) return from >= lo && from <= hi;
        float t0 = (lo - from) / step, t1 = (hi - from) / step;
        if (t0 > t1) (t0, t1) = (t1, t0);
        enter = Mathf.Max(enter, t0);
        leave = Mathf.Min(leave, t1);
        return enter <= leave;
    }

    /// <summary>
    /// Thread-scoped planning override for one manual or player road search: this thread's search and straightening
    /// go round <paramref name="zones"/>, keeping <paramref name="margin"/> metres from them so the road's levelling
    /// stays out too, except in the zones its own ends are in. Leaves the shared baseline (<see cref="s_planning"/>)
    /// and all other threads untouched; disposing restores this thread's previous override.
    /// </summary>
    public static IDisposable AvoidWhilePlanning(HashSet<Vector2s> zones, float margin)
    {
        Planning? previous = t_planningOverride;
        t_planningOverride = new Planning(new HashSet<Vector2s>(zones), margin, endsExempt: true);
        var its = new List<(float, float)> { (margin, 0f) };
        foreach (Vector2s zone in zones) its.Add((zone.x, zone.y));
        its.Sort(1, its.Count - 1, null);
        IDisposable round = GoesRound.Using(GoesRound.Part.Zones, its);
        System.Threading.Interlocked.Increment(ref s_threadOverridesActive);
        return new Restore(() =>
        {
            round.Dispose();
            t_planningOverride = previous;
            System.Threading.Interlocked.Decrement(ref s_threadOverridesActive);
        });
    }

    private sealed class Restore : IDisposable
    {
        private Action? m_undo;
        internal Restore(Action undo) => m_undo = undo;
        public void Dispose() { m_undo?.Invoke(); m_undo = null; }
    }

    private static Vector2s ZoneOf(Vector2 p) => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y));

    /// <summary>How many zones players had explored when this world was loaded (0 for a fresh world).</summary>
    public static int ExploredAtLoadCount => Current && s_generatedAtLoad != null ? s_generatedAtLoad.Count : 0;

    /// <summary>
    /// What a new network does with the explored land, said by whoever begins it (<see cref="BeginNewNetwork"/> takes one, with
    /// no default): the generation's request carries it from the load's answer or the operator's command to the generation.
    /// </summary>
    public sealed class Next
    {
        /// <summary>Set for a network that includes the explored land: the explored zones it leaves as they are.</summary>
        internal readonly HashSet<Vector2s>? IncludeKeeping;
        /// <summary>Set for a network that carries the previous network's own zones: those of them it leaves as they are.</summary>
        internal readonly HashSet<Vector2s>? CarryKeeping;
        private Next(HashSet<Vector2s>? include, HashSet<Vector2s>? carry) { IncludeKeeping = include; CarryKeeping = carry; }

        /// <summary>Neither includes the explored land nor carries any zone: every explored zone is left as it is. A world's first
        /// network when the answer is new land only (it has no previous network to carry), or the explored land is empty.</summary>
        public static readonly Next Nothing = new(null, null);

        /// <summary>
        /// The network includes the explored land: every zone explored before it (<see cref="Explored"/>) is written like a new
        /// one, except <paramref name="keep"/> (the zones players built in or dug), which are left exactly as they are and which
        /// its roads go round. For the first load's answer and for road_generate and road_regen_islands alike.
        /// </summary>
        public static Next IncludeExplored(IEnumerable<Vector2s> keep)
        {
            var kept = new HashSet<Vector2s>(keep);
            kept.IntersectWith(Explored);
            return new Next(kept, null);
        }

        /// <summary>
        /// The network does not include the explored land: it takes the previous network's own zones (<see cref="Owned"/>)
        /// with it, except <paramref name="keep"/> (those of them players built in or dug, ExistingWorldFirstLoad.PlayerMarkedZones
        /// read while the previous network is in memory), which it leaves as they are. Said by the operator's
        /// generation (RoadLifecycleManager.BeginForOperator), the one way a network is begun on a world that has had one.
        /// </summary>
        public static Next CarryForward(IEnumerable<Vector2s> keep)
        {
            var kept = new HashSet<Vector2s>(keep);
            kept.IntersectWith(Owned);
            return new Next(null, kept);
        }
    }

    /// <summary>
    /// The previous network's own zones: what its record would save now (<see cref="Record"/>), every zone generated so far
    /// that it does not leave as it is (generated with it in place, or admitted by a manual road). None before this world
    /// has had a network. A new network carries them forward (<see cref="BeginNewNetwork"/>).
    /// </summary>
    internal static HashSet<Vector2s> Owned
    {
        get
        {
            if (!Current || !s_hadNetwork) return new HashSet<Vector2s>();
            HashSet<Vector2s> owned = Explored;
            owned.ExceptWith(s_excluded);
            return owned;
        }
    }

    /// <summary>
    /// The explored land: the zones a new network leaves as they are unless it includes the explored land, but the previous
    /// network's own (<see cref="Owned"/>), which it carries forward. Every zone an earlier session generated; once this world
    /// has had a network, every zone generated so far this session too, where players may have built under it. A world's
    /// first network takes the zones generated this session before it (round the login point on a fresh world) as its own.
    /// </summary>
    internal static HashSet<Vector2s> Explored
    {
        get
        {
            var explored = new HashSet<Vector2s>(GeneratedAtLoad);
            if (Current && s_hadNetwork && ZoneSystem.instance != null) explored.UnionWith(ZoneSystem.instance.m_generatedZones);
            return explored;
        }
    }

    /// <summary>Whether the world's generated zones have been read for this world.</summary>
    internal static bool HasSnapshot => Current && s_generatedAtLoad != null;

    private static HashSet<Vector2s> GeneratedAtLoad =>
        Current && s_generatedAtLoad != null ? s_generatedAtLoad : new HashSet<Vector2s>();

    private static void Adopt()
    {
        if (Current) return;
        s_world = ZoneSystem.instance;
        s_generatedAtLoad = null;
        s_excluded = new HashSet<Vector2s>();
        StructurePlans.ForgetBuildableStaircases();
        s_hadNetwork = false;
        s_overExplored = false;
        s_carried = 0;
        s_planning = Planning.None;
    }

    /// <summary>
    /// The world's own data has been read (ZNet.ServerLoadWorld has returned):
    /// remember which zones it says were already generated. Nothing of this
    /// session has generated a zone yet, so this is exactly what earlier
    /// sessions left.
    /// </summary>
    public static void SnapshotWorld(IEnumerable<Vector2s>? generated)
    {
        Adopt();
        s_generatedAtLoad = generated == null ? new HashSet<Vector2s>() : new HashSet<Vector2s>(generated);
    }

    /// <summary>A last resort for a host path that skipped the world load: the zones generated by now.</summary>
    internal static void SnapshotIfMissing(IEnumerable<Vector2s>? generated)
    {
        if (!HasSnapshot) SnapshotWorld(generated);
    }

    /// <summary>
    /// A network was loaded from the save. Zones generated before this load
    /// are excluded unless the record says they were generated with this
    /// very network in place.
    /// </summary>
    public static void UseLoadedNetwork(int networkVersion, byte[]? record)
    {
        var excluded = new HashSet<Vector2s>(GeneratedAtLoad);
        if (TryRead(record, out int recordVersion, out HashSet<Vector2s> withNetwork) &&
            recordVersion == networkVersion && networkVersion != 0)
            excluded.ExceptWith(withNetwork);
        Adopt();
        s_excluded = excluded;
        StructurePlans.ForgetBuildableStaircases();
        s_hadNetwork = true;
        Log($"loaded network {networkVersion}: {s_excluded.Count} zone(s) generated before it are left as they are");
    }

    /// <summary>What the cutoff is for the network in memory (<see cref="Keep"/>), to put back with it (<see cref="PutBack"/>).</summary>
    internal sealed class State
    {
        internal object? World;
        internal HashSet<Vector2s> Excluded = new();
        internal bool HadNetwork;
    }

    /// <summary>The cutoff as it stands: an operator's generation keeps it, to put back with the network it was to replace
    /// if it publishes none. Read back from the world, that network would leave alone only the zones explored before this
    /// session; it left alone those explored this session before it too.</summary>
    internal static State Keep() => new()
    {
        World = Current ? s_world : null,
        Excluded = Current ? new HashSet<Vector2s>(s_excluded) : new HashSet<Vector2s>(),
        HadNetwork = Current && s_hadNetwork,
    };

    /// <summary>Put back the cutoff <see cref="Keep"/> took, for the same world; nothing planned goes round any zone after.</summary>
    internal static void PutBack(State state)
    {
        if (state.World == null || !ReferenceEquals(state.World, s_world) || !Current) return;
        s_excluded = new HashSet<Vector2s>(state.Excluded);
        StructurePlans.ForgetBuildableStaircases();
        s_hadNetwork = state.HadNetwork;
        s_overExplored = false;
        s_carried = 0;
        s_planning = Planning.None;
    }

    /// <summary>
    /// The network <see cref="BeginNewNetwork"/> began was published (at load, or by a command): from now on the writers
    /// leave alone the zones captured then, and nothing planned goes round any zone; with <paramref name="keepsPlanning"/> (a
    /// staged queue holds the run's session, StagedIslands: its islands, those being built beside the run among them, plan on
    /// round the same zones until it ends, <see cref="EndStaged"/>) what is planned keeps going round them.
    /// </summary>
    public static void UseNewNetwork(bool keepsPlanning = false)
    {
        bool included = s_overExplored;
        int carried = s_carried;
        s_hadNetwork = true;
        s_overExplored = false;
        s_carried = 0;
        if (!keepsPlanning) s_planning = Planning.None;
        Log(included
            ? $"new network over the explored land: {s_excluded.Count} explored zone(s) with player buildings or terrain edits are left as they are"
            : $"new network: {s_excluded.Count} zone(s) generated before it are left as they are" +
              (carried > 0 ? $"; {carried} zone(s) of the previous network carried forward" : ""));
    }

    /// <summary>
    /// A network's generation begins (main thread, before it chooses a destination, places one or starts a worker):
    /// the zones it leaves alone are captured now, once, and the network is published with them
    /// (<see cref="UseNewNetwork"/>): the explored land (<see cref="Explored"/>) but the previous network's own zones
    /// (<see cref="Owned"/>), which it carries forward, those players built in or dug excepted (<see cref="Next.CarryForward"/>);
    /// or, for a network that includes the explored land (<see cref="Next.IncludeExplored"/>), only the explored zones kept from
    /// it. A world's first network has no previous one: it leaves all the explored land alone. Not the zones its own
    /// generation places first (LocationsFirstLoad), where no player has been, which are where its roads go onto those
    /// locations' landings. While it runs the world holds still, so only that placing generates zones.
    ///
    /// Every network plans round exactly that set (<see cref="Avoids"/>), whoever starts it (the load, road_generate,
    /// road_regen_islands): it chooses no destination in it, and its roads go round it, with no exemption for the zones
    /// they end in. <paramref name="next"/> is what it does with the explored land, said by whoever begins it, never assumed.
    /// </summary>
    public static void BeginNewNetwork(Next next)
    {
        bool overExplored = Current && next.IncludeKeeping != null;
        int carried = 0;
        HashSet<Vector2s> excluded = overExplored ? new HashSet<Vector2s>(next.IncludeKeeping!) : Explored;
        if (!overExplored && Current && next.CarryKeeping != null)
        {
            // The previous network's own zones go with the new one, but those players built in or dug: the caller alone can
            // tell those apart (Next.CarryForward).
            HashSet<Vector2s> owned = Owned;
            owned.ExceptWith(next.CarryKeeping);
            excluded.ExceptWith(owned);
            carried = owned.Count;
        }
        Adopt();
        s_excluded = excluded;
        StructurePlans.ForgetBuildableStaircases();
        s_overExplored = overExplored;
        s_carried = carried;
        s_planning = Automatic(excluded);
    }

    /// <summary>What an automatic network plans round: <paramref name="zones"/> (copied), its roads keeping the writer's reach
    /// from them (RoadSpatialGrid.ZoneReach: how far a road point changes the ground, the zone gather's own reach), as a manual
    /// road's do (<see cref="AvoidWhilePlanning"/>): not only the centreline, the footprint goes round; no exemption for its ends.</summary>
    private static Planning Automatic(IEnumerable<Vector2s> zones) =>
        new(new HashSet<Vector2s>(zones), RoadSpatialGrid.ZoneReach(RoadConstants.RoadWidth), endsExempt: false);

    /// <summary>
    /// Staged generation (StagedIslands, main thread, before an island left for later is started, and as a zone of one being
    /// built is explored: what it plans from then on goes round it): the islands plan round
    /// the zones the published network leaves alone (<see cref="Excludes"/>: the set its first load captured and planned
    /// round) and <paramref name="explored"/>, the zones players generated while islands waited, as an automatic network
    /// plans (<see cref="Automatic"/>). Replaced whole, and only where the zones are others than before (what islands being built
    /// remember of their searches holds for the zones they were made round, <see cref="PlanningStamp"/>); the world, the excluded set and the record stay as they are (no new
    /// network begins). Nothing else plans meanwhile: a staged queue refuses manual roads and operators' runs.
    /// </summary>
    internal static void PlanStaged(IEnumerable<Vector2s> explored)
    {
        if (!Current) return;
        var zones = new HashSet<Vector2s>(s_excluded);
        zones.UnionWith(explored);
        if (!zones.SetEquals(s_planning.Zones)) s_planning = Automatic(zones);
    }

    /// <summary>Staged generation: <paramref name="zones"/>, explored while their island waited, are left alone from now on by
    /// every writer and saved as explored (<see cref="Record"/>), the excluded set replaced whole (workers read it). Main thread.</summary>
    internal static void ExcludeStaged(IEnumerable<Vector2s> zones) => Exclude(zones);

    private static void Exclude(IEnumerable<Vector2s> zones)
    {
        if (!Current) return;
        var excluded = new HashSet<Vector2s>(s_excluded);
        int before = excluded.Count;
        excluded.UnionWith(zones);
        if (excluded.Count == before) return;
        s_excluded = excluded;
        StructurePlans.ForgetBuildableStaircases();
    }

    /// <summary>Staged generation: the queue is done (empty, or its network ended): nothing planned goes round any zone.</summary>
    internal static void EndStaged() => s_planning = Planning.None;

    /// <summary>
    /// An operator's manual road crosses these zones: it is built in full there, so every writer (terrain, rocks,
    /// vegetation, bridge pieces) may write them from now on, and the record saves them as the network's. Returns the
    /// zones that were excluded until now, in a stable order, so the operator can be told which explored zones the
    /// road reshapes.
    /// </summary>
    public static List<Vector2s> Admit(IEnumerable<Vector2s> zones)
    {
        var admitted = new List<Vector2s>();
        if (!Current) return admitted;
        var excluded = new HashSet<Vector2s>(s_excluded);
        foreach (Vector2s zone in zones)
            if (excluded.Remove(zone)) admitted.Add(zone);
        if (admitted.Count == 0) return admitted;
        s_excluded = excluded;
        StructurePlans.ForgetBuildableStaircases();
        admitted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return admitted;
    }

    /// <summary>What the operator is told when a manual road builds in zones explored before the network.</summary>
    public static string AdmissionWarning(string what, IReadOnlyList<Vector2s> zones) =>
        $"Warning: {what} {zones.Count} zone(s) explored before the road network. They are now treated " +
        "like land explored after it: every road there is built in full, over whatever stands on its line. Zones: " +
        string.Join(", ", System.Linq.Enumerable.Select(zones, z => $"({z.x}, {z.y})")) + ".";

    /// <summary>Undo <see cref="Admit"/>: the road it was for was not added after all, or is undone (RoadNetworkCommitLog.CloseOpened).</summary>
    internal static void Readmit(IEnumerable<Vector2s> zones) => Exclude(zones);

    /// <summary>
    /// The world is going away. With the world named, only its own state is
    /// dropped: a late teardown of an earlier world leaves the current one's.
    /// </summary>
    public static void Forget(object? world = null)
    {
        if (world != null && !ReferenceEquals(world, s_world)) return;
        s_world = null;
        s_hadNetwork = false;
        s_generatedAtLoad = null;
        s_excluded = new HashSet<Vector2s>();
        StructurePlans.ForgetBuildableStaircases();
        s_overExplored = false;
        s_carried = 0;
        s_planning = Planning.None;
    }

    /// <summary>
    /// How much of the road a terrain writer lays at this point, from 0 to 1: its change to the
    /// ground (level and smooth) and its paint. A zone left as it is keeps its own ground, so a road
    /// that leaves it for a zone the network writes would start with a step (up to the earthwork
    /// cap) and a hard paint line on the zone border. Instead the road fades in: 0 on the border of
    /// an excluded zone, rising evenly to 1 at <see cref="SeamFadeDistance"/> from it. Distance is
    /// measured to the excluded zone's square, so a border the road crosses on a slant, or a zone
    /// that only touches at a corner, fades by how close the ground really is. With nothing
    /// excluded (a fresh world) this is exactly 1 everywhere.
    /// </summary>
    public static float SeamWeight(Vector2 point) => SeamWeight(point, out _);

    /// <summary><see cref="SeamWeight(Vector2)"/>, and the excluded zone it is measured to (the nearest), whose ground
    /// the fade starts from (RoadTerrainModifier); meaningless where the weight is 1.</summary>
    public static float SeamWeight(Vector2 point, out Vector2s kept)
    {
        kept = default;
        HashSet<Vector2s> excluded = s_excluded;
        return Current && excluded.Count > 0 ? SeamWeight(point, excluded, out kept) : 1f;
    }

    /// <summary>
    /// Whether any point of this zone can be faded: an excluded zone is among its eight
    /// neighbours or is the zone itself. The fade is shorter than a zone, so nothing further away counts. Writers ask
    /// once per zone and skip <see cref="SeamWeight(Vector2)"/> where this is false.
    /// </summary>
    public static bool SeamNear(Vector2s zone)
    {
        HashSet<Vector2s> excluded = s_excluded;
        if (!Current || excluded.Count == 0) return false;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var near = new Vector2s((short)(zone.x + dx), (short)(zone.y + dy));
                if (excluded.Contains(near)) return true;
            }
        return false;
    }

    /// <summary><see cref="SeamWeight(Vector2)"/> against a given excluded set (tests).</summary>
    internal static float SeamWeight(Vector2 point, ICollection<Vector2s> excluded) => SeamWeight(point, excluded, out _);

    private static float SeamWeight(Vector2 point, ICollection<Vector2s> excluded, out Vector2s kept)
    {
        kept = default;
        if (excluded.Count == 0) return 1f;
        // The fade is shorter than a zone, so only the point's own zone and its eight neighbours can be near.
        Vector2s home = ZoneSystem.GetZone(new Vector3(point.x, 0f, point.y));
        float nearest = SeamFadeDistance;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var zone = new Vector2s((short)(home.x + dx), (short)(home.y + dy));
                if (!excluded.Contains(zone)) continue;
                Vector3 centre = ZoneSystem.GetZonePos(zone);
                float outX = Mathf.Max(0f, FloatBits.Abs(point.x - centre.x) - RoadConstants.HalfZoneSize);
                float outZ = Mathf.Max(0f, FloatBits.Abs(point.y - centre.z) - RoadConstants.HalfZoneSize);
                float distance = Mathf.Sqrt(outX * outX + outZ * outZ);
                if (distance < nearest) { nearest = distance; kept = zone; }
            }
        return nearest >= SeamFadeDistance ? 1f : nearest / SeamFadeDistance;
    }

    /// <summary>
    /// The record to save with the network: every zone generated by now that
    /// is not excluded, i.e. generated with this network in place.
    /// Format: [format=1][network version][count] then [x][y] per zone as 16-bit ints.
    /// </summary>
    public static byte[]? Record(int networkVersion, IEnumerable<Vector2s> generatedNow)
    {
        // Not this world's state: saying nothing beats saying every zone is the network's.
        if (!Current) return null;
        var zones = new List<Vector2s>();
        foreach (Vector2s zone in generatedNow)
            if (!Excludes(zone)) zones.Add(zone);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        writer.Write(RecordFormat);
        writer.Write(networkVersion);
        writer.Write(zones.Count);
        foreach (Vector2s zone in zones)
        {
            writer.Write(zone.x);
            writer.Write(zone.y);
        }
        return ms.ToArray();
    }

    internal static bool TryRead(byte[]? record, out int networkVersion, out HashSet<Vector2s> zones)
    {
        networkVersion = 0;
        zones = new HashSet<Vector2s>();
        if (record == null || record.Length == 0) return false;
        try
        {
            using var ms = new MemoryStream(record);
            using var reader = new BinaryReader(ms);
            if (reader.ReadInt32() != RecordFormat) return false;
            int version = reader.ReadInt32();
            int count = reader.ReadInt32();
            if (count < 0 || count > RoadNetworkPersistence.MaxSavedZones) return false;
            for (int i = 0; i < count; i++)
                zones.Add(new Vector2s(reader.ReadInt16(), reader.ReadInt16()));
            if (ms.Position != ms.Length) { zones.Clear(); return false; }
            networkVersion = version;
            return true;
        }
        catch (Exception)
        {
            zones.Clear();
            return false;
        }
    }

    private static void Log(string line) =>
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"[CUTOFF] {line}");
}
