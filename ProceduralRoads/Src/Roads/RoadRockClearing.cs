using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Automatic rock clearing: the rocks clipping the road are looked for over
/// the loaded zones, every half second, the zone nearest the
/// player (ZNet's reference position) first of those that need a look and are
/// ready, then the next nearest while a probe leaves nothing to carve and the bake's frame budget lasts (<see cref="RoadRockPolicy.ProbeNearestFirst"/>), so a road is walkable
/// without anyone clearing it by hand and the zone a fast explorer stands in
/// is not left waiting behind others. Natural boulders in every supported
/// biome, and Mistlands rocks and cliffs, are cleared as
/// <see cref="Mode"/> says; never location parts, player pieces or objects
/// another peer owns (their zone is looked at again on the next pass, once
/// ownership has settled). Networked rocks are destroyed through ZNetScene and
/// stay gone; local scenery is rebuilt on reload and cleared again.
/// </summary>
public static class RoadRockClearing
{
    private static float s_next;
    private static readonly List<Heightmap> s_candidates = new List<Heightmap>();
    private static readonly List<float> s_distances = new List<float>();
    private static readonly List<int> s_order = new List<int>();
    /// <summary>Each candidate's probe radius, its own rocks' reach (RoadRockPolicy.OwnRockReach), set when it is found ready.</summary>
    private static readonly List<float> s_reach = new List<float>();
    private static readonly List<GameObject> s_own = new List<GameObject>();
    /// <summary>The tick's start, and the zones it has read for readiness or probed: the frame budget counts both.</summary>
    private static long s_tickStart;
    private static int s_worked;
    private static double TickMs() => RoadRockStats.Ms(RoadRockStats.Now - s_tickStart);
    /// <summary>
    /// Loaded zones the pass has finished with, by heightmap instance id: the
    /// road network they were checked against, and how far round their centre
    /// (infinite: their rocks were not read). Carved and removed rocks stay
    /// that way in the zone's saved objects, so a finished zone has nothing
    /// left until it is loaded again (a new heightmap, and local scenery
    /// rebuilt) or the network changes near it (RoadRockPolicy.StillFinished).
    /// </summary>
    private static readonly Dictionary<int, (int version, Vector3 centre, float reach)> s_done = new();
    /// <summary>Zones left for later, by heightmap instance id: not looked at again before this time.</summary>
    private static readonly Dictionary<int, float> s_retryAt = new Dictionary<int, float>();
    private const float RetryDelay = 2f;
    /// <summary>
    /// Zones whose only movers are outside the game's active area round the player (RoadRockPolicy.ZoneVerdict
    /// .WaitForPlayerZone): held in <see cref="s_retryAt"/> with no due time, and released together when the player's
    /// zone or the road network differs from the one they waited from, so an idle player costs nothing.
    /// </summary>
    private static readonly List<int> s_waiting = new List<int>();
    private static Vector2s s_waitedFrom;
    private static int s_waitedVersion;
    private static readonly List<ZDO> s_zdos = new List<ZDO>();

    /// <summary>
    /// The carves the last pass decided, applied over the frames after it: a carve (the swap to the fractured copy,
    /// the chunks' saved healths, the mesh rebuilt) is Unity work, ~18 ms each, and a pass carving several in its one
    /// frame held that frame for 60 to 130 ms. Each frame carves while it is inside the bake's frame budget
    /// (ServerTerrainBake.FrameBudgetMs), at least one; no new pass starts until they are done, and the zone is
    /// judged done or due again only then, as it was when the carves ran in the pass.
    /// </summary>
    private static readonly List<RoadRockProbe.PendingCarve> s_carves = new List<RoadRockProbe.PendingCarve>();
    private static int s_carveNext;
    /// <summary>The pass the pending carves came from, and what it found (read before any later pass overwrites it).</summary>
    private static Pass? s_pass;

    private sealed class Pass
    {
        public Heightmap Map = null!;
        public Vector2s Zone;
        public string Line = "";
        public float Radius;
        public int Version, Cleared, GroundMisses, NotOwner, Unowned, Skipped;
    }

    public static void Reset() { s_next = 0f; s_done.Clear(); s_retryAt.Clear(); s_waiting.Clear(); s_carves.Clear(); s_carveNext = 0; s_pass = null; }

    /// <summary>A structure was laid with no change to the network (VegetationClearing.Reached): the loaded zones whose
    /// look reads any of <paramref name="zones"/> are looked at again, as after an append, its new clearances with the rest.</summary>
    internal static void LookAgain(IEnumerable<Vector2s> zones)
    {
        var changed = new HashSet<Vector2s>(zones);
        foreach (int id in new List<int>(s_done.Keys))
            if (RoadRockPolicy.Reads(s_done[id].centre, s_done[id].reach, changed.Contains)) s_done.Remove(id);
    }

    public static void Tick(RoadRules rules)
    {
        RoadRockStats.MaybeLog();
        if (!RoadLifecycleManager.WritesTheNetwork || ZoneSystem.instance == null || ZNetScene.instance == null) return;
        if (s_pass != null) { CarveSome(s_pass, rules); return; }
        if (Time.unscaledTime < s_next) return;
        s_next = Time.unscaledTime + 0.5f;
        var maps = Heightmap.GetAllHeightmaps();
        if (maps == null || maps.Count == 0) return;
        int version = RoadSpatialGrid.RoadNetworkVersion;
        ReleaseWaiting(version);
        // Of the zones that still need a look, the one nearest the player (ZNet's reference position, the one the game
        // simulates round) first, so the zone a fast explorer stands in does not wait behind others; a probe that leaves
        // no carves lets the next nearest ready zone be probed in the same tick, inside the bake's frame budget (at least
        // one probe), and one that leaves carves ends the tick. Finished and distant-LOD zones cost nothing and are left
        // out before the order is taken.
        s_candidates.Clear();
        s_distances.Clear();
        s_reach.Clear();
        Vector3 reference = ZNet.instance != null ? ZNet.instance.GetReferencePosition() : Vector3.zero;
        for (int i = 0; i < maps.Count; i++)
        {
            var candidate = maps[i];
            if (candidate == null) continue;
            if (s_done.TryGetValue(candidate.GetInstanceID(), out var done) && done.version == version) { RoadRockStats.Skipped++; continue; }
            // A distant low-detail heightmap has no collider and no objects: nothing to probe.
            if (candidate.IsDistantLod) continue;
            Vector3 at = candidate.transform.position;
            s_candidates.Add(candidate);
            s_reach.Add(RoadRockPolicy.ZoneCornerReach);
            s_distances.Add(RoadRockPolicy.FlatDistanceSquared(at.x - reference.x, at.z - reference.z));
        }
        s_tickStart = RoadRockStats.Now;
        s_worked = 0;
        RoadRockPolicy.ProbeNearestFirst(s_distances, s_order, i => IsReady(i, version),
            i => Probe(s_candidates[i], s_reach[i], version, rules), TickMs, ServerTerrainBake.FrameBudgetMs);
    }

    /// <summary>Whether a zone is to be probed now (the order of the checks is the pass's): the network may touch it (else it
    /// is marked done), it is not waiting on its retry time, it was not finished with on a network that is the same near it, its terrain is written and its area is ready, and then it needs
    /// a look (else it is marked done): road, or a road point or structure within its own rocks' reach, which is its probe's
    /// radius (<see cref="s_reach"/>).</summary>
    private static bool IsReady(int index, int version)
    {
        Heightmap candidate = s_candidates[index];
        Vector3 centre = candidate.transform.position;
        Vector2s candidateZone = ZoneSystem.GetZone(centre);
        // A zone explored before the road network keeps its rocks (NetworkCutoff).
        if (!RoadRockPolicy.MayTouch(centre, centre)) { MarkDone(candidate, version, float.PositiveInfinity); return false; }
        // Not yet: every saved object round the zone must have its instance
        // (the game creates them over several frames) and the terrain its
        // collider, and its road terrain must be written, or the road is
        // judged on the ungraded ground. Looked at again when it is ready.
        if (s_retryAt.TryGetValue(candidate.GetInstanceID(), out float retry) && Time.unscaledTime < retry) { RoadRockStats.NotReady++; return false; }
        // Its readiness and its own rocks are read from every object round it (the area's instances, the zone's rocks' colliders):
        // work the tick's budget counts, as a probe is, so a wave of zones loading does not hold one frame (at least one per tick).
        if (!RoadRockPolicy.CarvesMoreThisFrame(s_worked, TickMs(), ServerTerrainBake.FrameBudgetMs)) { RoadRockStats.NotReady++; return false; }
        s_worked++;
        if (s_done.TryGetValue(candidate.GetInstanceID(), out var done))
        {
            if (RoadRockPolicy.StillFinished(done.centre, done.reach, done.version))
            {
                MarkDone(candidate, version, done.reach);
                RoadRockStats.Skipped++;
                return false;
            }
            // Asked once: it is looked at again, when it is ready.
            s_done.Remove(candidate.GetInstanceID());
        }
        if (!TerrainWritten(candidate, centre) ||
            !ZNetScene.instance.IsAreaReady(centre)) { RoadRockStats.NotReady++; return false; }
        // Its own rocks are all alive now: a zone with road, or with a road or structure within their reach (a rock of a
        // roadless zone reaching over the road next door), is looked at that far (RoadRockPolicy.OwnRockReach, the
        // server's ghost and saved-rock passes' rule).
        float reach = RoadRockPolicy.OwnRockReach(centre, OwnObjects(candidateZone), RoadRockCarve.FracturedFrom());
        if (!RoadRockPolicy.ZoneNeedsLook(candidateZone, centre, reach)) { MarkDone(candidate, version, reach); return false; }
        s_reach[index] = reach;
        return true;
    }

    /// <summary>The live objects saved in a zone (its rocks are networked: their saved data stands in the zone of their root).</summary>
    private static List<GameObject> OwnObjects(Vector2s zone)
    {
        s_own.Clear();
        s_zdos.Clear();
        ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(0, 0), s_zdos);
        foreach (var zdo in s_zdos)
            if (ZNetScene.instance.FindInstance(zdo) is ZNetView view && view != null) s_own.Add(view.gameObject);
        s_zdos.Clear();
        return s_own;
    }

    /// <summary>One zone's pass over <paramref name="radius"/> round its centre (its own rocks' reach). True when it left
    /// carves to run over the next frames (the zone is judged when they are done); false when it was judged here.</summary>
    private static bool Probe(Heightmap map, float radius, int version, RoadRules rules)
    {
        Vector2s zone = ZoneSystem.GetZone(map.transform.position);
        // Objects created or moved since the last physics step are not where the
        // overlap queries look until the transforms are synced (the server's
        // pass for peers does the same).
        long sync = RoadRockStats.Now;
        Physics.SyncTransforms();
        RoadRockStats.SyncTicks += RoadRockStats.Now - sync;
        s_carves.Clear();
        s_carveNext = 0;
        var lines = RoadRockProbe.RunPass(map.transform.position, radius, s_carves, out int cleared, rules);
        var pass = new Pass
        {
            Map = map, Zone = zone, Radius = radius, Line = lines[0], Version = version, Cleared = cleared,
            GroundMisses = RoadRockProbe.LastGroundMisses, NotOwner = RoadRockProbe.LastNotOwner, Unowned = RoadRockProbe.LastUnowned,
        };
        // The carves go over the next frames; the zone is judged once they are done.
        if (s_carves.Count > 0) { s_pass = pass; return true; }
        Finish(pass);
        return false;
    }

    /// <summary>Whether a zone's road terrain is written, the one owner of the test: its heightmap <paramref name="map"/> has
    /// no rebuild queued, and the zone at <paramref name="zonePos"/> owes no road write
    /// (<see cref="RoadTerrainModifier.TerrainSettled"/>: none reaches it, or its compiler has it). The pass and the carve's
    /// fragment ground ask it alike; the pass waits for the zone's objects too. The one owner of terrain settled, and
    /// whether the world is held (docs/OWNERS.md).</summary>
    internal static bool TerrainWritten(Heightmap map, Vector3 zonePos) =>
        !map.HaveQueuedRebuild() && RoadTerrainModifier.TerrainSettled(zonePos);

    /// <summary>This frame's share of the pending carves, then the zone judged once the last is done. A zone unloaded
    /// meanwhile (its heightmap gone) drops what is left: its next heightmap is a new zone to the pass.</summary>
    private static void CarveSome(Pass pass, RoadRules rules)
    {
        if (pass.Map == null)
        {
            s_carves.Clear(); s_carveNext = 0; s_pass = null;
            return;
        }
        long started = RoadRockStats.Now;
        // As the pass: objects created or moved since the last physics step are synced first.
        Physics.SyncTransforms();
        RoadRockStats.SyncTicks += RoadRockStats.Now - started;
        Vector3 centre = pass.Map.transform.position;
        float dropRadius = RoadRockProbe.DropRadius(pass.Radius);
        int dropsBefore = RoadRockCarve.DropsNear(centre, dropRadius);
        int done = 0;
        while (s_carveNext < s_carves.Count &&
               RoadRockPolicy.CarvesMoreThisFrame(done, RoadRockStats.Ms(RoadRockStats.Now - started), ServerTerrainBake.FrameBudgetMs))
        {
            switch (RoadRockProbe.CarveDeferred(s_carves[s_carveNext++], rules))
            {
                case RoadRockProbe.DeferredOutcome.Carved:
                case RoadRockProbe.DeferredOutcome.RemovedWhole:
                    pass.Cleared++;
                    break;
                case RoadRockProbe.DeferredOutcome.Skipped:
                    pass.Skipped++;
                    break;
            }
            done++;
        }
        RoadRockProbe.WarnIfDropsRose(centre, dropsBefore, RoadRockCarve.DropsNear(centre, dropRadius));
        RoadRockStats.EndCarveFrame(started);
        if (s_carveNext < s_carves.Count) return;
        s_carves.Clear(); s_carveNext = 0; s_pass = null;
        Finish(pass);
    }

    /// <summary>The zone after its pass and carves: done only when the ground answered at every road point, nothing was
    /// left for another peer that owns it (or skipped since the pass), and nothing round it will still move.</summary>
    private static void Finish(Pass pass)
    {
        int version = pass.Version;
        Heightmap map = pass.Map;
        Vector2s zone = pass.Zone;
        bool notOwner = pass.NotOwner > 0 || pass.Skipped > 0;
        float settledBy = Time.time;
        int unsimulated = 0;
        int settling = pass.GroundMisses == 0 && !notOwner ? Settling(map.transform.position, null, out settledBy, out unsimulated) : 0;
        string skipped = pass.Skipped > 0 ? $" ({pass.Skipped} carve(s) skipped: the rock went or passed to another peer)" : "";
        var verdict = RoadRockPolicy.JudgeZone(pass.GroundMisses, notOwner, settling, unsimulated, pass.Unowned);
        if (verdict == RoadRockPolicy.ZoneVerdict.Done)
        {
            MarkDone(map, version, pass.Radius);
            s_retryAt.Remove(map.GetInstanceID());
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"Road rocks: zone {zone} done: {pass.Line}");
        }
        else if (verdict == RoadRockPolicy.ZoneVerdict.WaitForPlayerZone)
        {
            // Zones already waiting from another player zone are released first, so every waiter shares one origin.
            ReleaseWaiting(version);
            if (s_retryAt.Count > 1024) { s_retryAt.Clear(); s_waiting.Clear(); }
            s_waitedFrom = PlayerZone();
            s_waitedVersion = version;
            s_retryAt[map.GetInstanceID()] = float.PositiveInfinity;
            s_waiting.Add(map.GetInstanceID());
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"Road rocks: zone {zone} waits for the player's zone to change " +
                $"({unsimulated} object(s) to fall or push up outside the active area round the player, which the game does not move until it is in it" +
                $"{(pass.Unowned > 0 ? $", {pass.Unowned} rock(s) nobody owns until the active area reaches it" : "")}){skipped}: {pass.Line}");
        }
        else
        {
            if (s_retryAt.Count > 1024) { s_retryAt.Clear(); s_waiting.Clear(); }
            // Objects still to fall move on their own schedule (a first check 20 s
            // after they wake): look again once they have, not every retry delay.
            float wait = settling > 0 ? Mathf.Clamp(settledBy - Time.time, RetryDelay, 30f) : RetryDelay;
            s_retryAt[map.GetInstanceID()] = Time.unscaledTime + wait;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"Road rocks: zone {zone} again later ({pass.GroundMisses} road points without ground" +
                $"{(notOwner ? ", a rock owned elsewhere" : "")}{(settling > 0 ? $", {settling} object(s) still to fall or push up, again in {Mathf.Clamp(settledBy - Time.time, RetryDelay, 30f):F1} s" : "")}{(unsimulated > 0 ? $", {unsimulated} more outside the active area round the player" : "")}){skipped}: {pass.Line}");
        }
        if (pass.Cleared > 0)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"Road rocks: cleared {pass.Cleared} in zone {zone}");
    }

    /// <summary>The zone of ZNet's reference position: the one StaticPhysics is simulated round (SlowUpdater).</summary>
    private static Vector2s PlayerZone() => ZoneSystem.GetZone(ZNet.instance != null ? ZNet.instance.GetReferencePosition() : Vector3.zero);

    /// <summary>Lets the zones waiting for the player's zone be looked at again once it or the network changed.</summary>
    private static void ReleaseWaiting(int version)
    {
        if (s_waiting.Count == 0 || !RoadRockPolicy.ReleasesWaiting(s_waitedFrom, s_waitedVersion, PlayerZone(), version)) return;
        foreach (int id in s_waiting) s_retryAt.Remove(id);
        s_waiting.Clear();
    }

    /// <summary>
    /// Objects round a zone that the game will still move: StaticPhysics drops
    /// an object that sits above its fall height (and lifts one below the
    /// ground) on its first check, 20 s after it wakes, and on every check
    /// after. Cutting a road lowers the ground, so a rock beside the cut drops
    /// into the road seconds after the zone loads (measured: 3 m, into 12 road
    /// points, 9 s after load, after the pass had found the road clear). A zone
    /// is finished only when nothing round it will move. Same fall height as
    /// StaticPhysics.GetFallHeight. Only objects the game simulates now count
    /// (RoadRockPolicy.HoldsZone); one outside the active area round the player
    /// is counted in <c>unsimulated</c> instead, since the game does not move it
    /// until the player comes closer.
    /// </summary>
    private static int Settling(Vector3 zoneCentre, out int unsimulated) => Settling(zoneCentre, null, out _, out unsimulated);

    /// <summary>StaticPhysics.m_updateTime: when an object's first fall check is due (Time.time).</summary>
    private static readonly System.Reflection.FieldInfo? s_updateTime =
        typeof(StaticPhysics).GetField("m_updateTime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <param name="settledBy">Time.time by which every one of them will have moved: their first
    /// check (m_updateTime) is past, plus the fall itself (0.2 m every 0.05 s).</param>
    private static int Settling(Vector3 zoneCentre, List<string>? named, out float settledBy, out int unsimulated)
    {
        settledBy = Time.time;
        unsimulated = 0;
        Vector2s playerZone = PlayerZone();
        s_zdos.Clear();
        ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(zoneCentre), new SimulationDistance(1, 0), s_zdos);
        int count = 0;
        foreach (var zdo in s_zdos)
        {
            var view = ZNetScene.instance.FindInstance(zdo);
            if (view == null) continue;
            var physics = view.GetComponent<StaticPhysics>();
            if (physics == null) continue;
            float to = physics.transform.position.y;
            bool moves = physics.IsFalling || FallTarget(physics, out to);
            if (!moves) continue;
            // StaticPhysics.SUpdate's own condition, round the zone SlowUpdater passes it: the area decides only whether
            // a fall starts; one already falling runs on outside it.
            bool simulated = physics.IsFalling || !ZNetScene.OutsideActiveArea(physics.transform.position, playerZone);
            if (RoadRockPolicy.HoldsZone(moves, simulated))
            {
                count++;
                float due = s_updateTime != null ? (float)s_updateTime.GetValue(physics) : Time.time + 20f;
                float fall = FloatBits.Abs(physics.transform.position.y - (physics.IsFalling ? physics.transform.position.y : to)) / 0.2f * 0.05f;
                settledBy = Mathf.Max(settledBy, Mathf.Max(due, Time.time) + fall + 0.5f);
            }
            else unsimulated++;
            if (named != null && named.Count < 12)
            {
                Vector3 p = physics.transform.position;
                named.Add(System.FormattableString.Invariant(
                    $"  settling: {RoadRockCarve.PrefabName(view.gameObject, view)} at ({p.x:F1},{p.y:F2},{p.z:F1}) -> y {(physics.IsFalling ? p.y : FallTarget(physics, out float t2) ? t2 : p.y):F2}{(physics.IsFalling ? " (falling)" : "")}{(simulated ? "" : " (outside the active area)")} fall={physics.m_fall} pushUp={physics.m_pushUp} checkSolids={physics.m_checkSolids}"));
            }
        }
        return count;
    }

    /// <summary>
    /// Where StaticPhysics will move an object on its next check, if anywhere:
    /// down to its fall height (the game's own StaticPhysics.GetFallHeight: the solid
    /// height round it with m_checkSolids, else the ground) when it is above it, or up
    /// to the ground when it is below it (PushUp, copied: the game's moves the object).
    /// False when it stays put.
    /// </summary>
    internal static bool FallTarget(StaticPhysics physics, out float y)
    {
        Vector3 p = physics.transform.position;
        y = p.y;
        float floor = physics.GetFallHeight();
        if (physics.m_fall && p.y > floor + 0.05f) { y = floor; return true; }
        if (physics.m_pushUp && NaturalGround.Live(p, out float under) && p.y < under - 0.05f) { y = under; return true; }
        return false;
    }

    /// <summary>
    /// Why the automatic pass does or does not look at the zone round a point
    /// (a diagnostic: a static method a console tool can call with a point).
    /// </summary>
    public static List<string> Describe(Vector3 point)
    {
        var lines = new List<string>();
        var zone = ZoneSystem.GetZone(point);
        var map = Heightmap.FindHeightmap(point);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        lines.Add($"zone {zone}: roads available {RoadLifecycleManager.HasNetwork}, network {version}, road points in zone {RoadSpatialGrid.GetRoadPointsInZone(zone).Count}");
        if (map == null) { lines.Add("no heightmap here"); return lines; }
        bool listed = Heightmap.GetAllHeightmaps().Contains(map);
        bool done = s_done.TryGetValue(map.GetInstanceID(), out var finished);
        lines.Add($"heightmap {map.GetInstanceID()} in the pass's list {listed}, distant LOD {map.IsDistantLod}, rebuild queued {map.HaveQueuedRebuild()}, " +
                  $"area ready {(ZNetScene.instance != null && ZNetScene.instance.IsAreaReady(map.transform.position))}, terrain settled {RoadTerrainModifier.TerrainSettled(map.transform.position)}, " +
                  $"done {(done ? (finished.version == version ? "yes" : $"for network {finished.version}, {finished.reach:F0} m round it") : "no")}, still to settle {Settling(map.transform.position, out int outside)} (and {outside} outside the active area round the player, " +
                  $"waiting {s_waiting.Contains(map.GetInstanceID())}); {s_done.Count} zones marked; " +
                  $"{Heightmap.GetAllHeightmaps().Count} heightmaps listed");
        Settling(map.transform.position, lines, out float by, out _);
        lines.Add($"  settled by t={by:F1} (now {Time.time:F1})");
        return lines;
    }

    private static void MarkDone(Heightmap map, int version, float reach)
    {
        // Ids of unloaded zones pile up; forgetting them all costs one more look per loaded zone.
        if (s_done.Count > 1024) s_done.Clear();
        s_done[map.GetInstanceID()] = (version, map.transform.position, reach);
    }
}
