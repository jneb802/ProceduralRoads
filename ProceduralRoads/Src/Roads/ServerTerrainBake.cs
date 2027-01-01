using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProceduralRoads;

/// <summary>
/// Road terrain for players who do not have the mod: the server writes it into
/// each zone's terrain compiler ZDO, which every client applies with vanilla
/// code. A dedicated server keeps only the zones near it loaded, so every other
/// zone a road touches is written here.
///
/// Two paths, both through RoadTerrainModifier:
///   - a zone generated for a remote peer ("ghost" generation) is written while
///     the game still has its heightmap (OnGhostZoneGenerated);
///   - zones generated earlier without the roads are written from a queue, in
///     bounded slices of each frame, on a temporary copy of the zone's terrain
///     (Tick).
///
/// A zone whose compiler carries the current network version is left alone, so
/// a restart writes nothing twice and later player edits survive.
/// </summary>
public static partial class ServerTerrainBake
{
    /// <summary>A developer's look at where each player stands against the road under them (Src/Debug).</summary>
    static partial void ProbePeers();

    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Main-thread time the queue may use per frame; the in-world rock pass spreads its carves by it too
    /// (RoadRockClearing).</summary>
    internal const double FrameBudgetMs = 8.0;
    /// <summary>Terrain requests the bake may have waiting in the game's heightmap builder at once: half the game's 16
    /// ready slots (HeightmapBuilder.m_maxReadyQueue; HeightmapBuilder.BuildThread evicts the oldest past them), so
    /// finished builds are not evicted before the bake takes them and the game's own streaming keeps the other half.</summary>
    private static readonly int MaxBuilderRequests = ServerBakeBuilderRequests.HalfTheReadyList(HeightmapBuilder.m_maxReadyQueue);
    /// <summary>A zone whose terrain has not been built after this many tries is given up (which also bounds how long
    /// the loading screen holds the first spawn for the bake, ServerBakeLoadScreen).</summary>
    private const int MaxNotReadyTries = 2000;
    /// <summary>How long a zone waits before it is tried again: for its compiler's owner, for a player to move off, after a failed write.</summary>
    private const float RetryDelaySeconds = 10f;
    private const float ProgressEverySeconds = 10f;
    private const float GhostLogEverySeconds = 30f;
    private static readonly ServerBakeLoadScreen s_loadScreen = new();
    /// <summary>Frame time the bake used behind the loading screen; at the host's first spawn, frame time used so far (-1 before).</summary>
    private static double s_heldMs, s_busyAtSpawn = -1;
    /// <summary>The most generated zones the queue has held still to write, for the loading screen's bar.</summary>
    private static int s_loadScreenTotal;

    private static int s_version;
    private static readonly List<Vector2s> s_queue = new();
    private static readonly HashSet<Vector2s> s_appendClearImmediate = new();
    private static int s_next;
    private static readonly Dictionary<Vector2s, int> s_notReady = new();
    private static readonly ServerBakeBuilderRequests s_requests = new(MaxBuilderRequests);
    private static readonly Stopwatch s_wall = new();
    private static double s_busyMs;
    private static float s_nextProgress;
    private static float s_nextRepairCheck;
    /// <summary>
    /// The one owner of "when does this zone come round again, and how many
    /// more tries is it worth": deferrals and repair budgets both. A second
    /// scheduler is how a zone came back after it had been given up.
    /// </summary>
    private static GhostRepairLedger s_ghostRepair => GhostRepairLedger.Bake;
    private static readonly ServerBakeFaults s_faults = new();
    private static bool s_finished;
    private static int s_loggedGhost;
    private static float s_nextGhostLog;
    private static Counts s_counts;

    private struct Counts
    {
        public int Zones, Created, Rewritten, LiveWritten, Current, Ungenerated, BeforeNetwork, Loaded, Duplicates, Failed, BridgeZones;
        public int NothingToWrite, VegetationZones, VegetationRemoved, VegetationTurned, SavedRocks, GhostRocks, GhostSettled;
        public int GhostCreated, GhostRewritten, GhostFailed;
        /// <summary>Zones written (or found with nothing to write) for their laid walks alone, no road point reaching them.</summary>
        public int WalksOnly;
        public long Bytes;
        public double GhostMs;
    }

    /// <summary>What a try at a zone came to. NotInPlace: finished for now, but the zone does not carry the road (failed, given up,
    /// duplicate compilers), so its rocks are not judged and its vegetation is not marked cleared against it. <see cref="Outcome.More"/>: a step of it filled the frame, so the rest is done when it
    /// comes back, first in the next slice.</summary>
    private enum Outcome { Done, NotInPlace, TerrainNotReady, Waiting, More }

    /// <summary>The zone whose clearing was left to its next try (<see cref="Outcome.More"/>), so it is left once at most.</summary>
    private static Vector2s? s_clearedNext;
    /// <summary>The zone whose saved rocks are being carved over several tries, and how many it has left (<see cref="ClearSavedRocks"/>).</summary>
    private static (Vector2s? zone, int left) s_carves;

    /// <summary>What a write on a ghost zone's terrain did (ServerBakePlanner.ReportOf).</summary>
    private enum WriteResult { Written, NothingToWrite, Failed }

    /// <summary>Prefab hashes of the game's own vegetation (ZoneSystem.m_vegetation), per world.</summary>
    private static HashSet<int>? s_vegetationPrefabs;


    /// <summary>Forget the queue: the world is going away.</summary>
    public static void Reset()
    {
        s_version = 0;
        s_queue.Clear();
        s_appendClearImmediate.Clear();
        s_next = 0;
        s_notReady.Clear();
        s_requests.Clear();
        s_wall.Reset();
        s_busyMs = 0;
        s_finished = false;
        s_counts = default;
        s_vegetationPrefabs = null;
        s_clearedNext = null;
        s_carves = default;
        s_ghostRepair.Clear();
        s_faults.Clear();
        s_loadScreen.Clear();
        DropKeptBuild();
        s_heldMs = 0;
        s_loadScreenTotal = 0;
        s_busyAtSpawn = Player.m_localPlayer != null ? 0 : -1;
    }

    /// <summary>
    /// Whether the host's first spawn waits for the bake (RoadGeneration_Patch holds respawn for it): a host with a
    /// player of its own (a dedicated server has no loading screen), the game still waiting to spawn it for the first
    /// time (Game.m_firstSpawn), and the bake owing work it can still do (ServerBakeLoadScreen says when it lets go).
    /// </summary>
    internal static bool HoldsFirstSpawn => s_loadScreen.Holds(BeforeFirstSpawn(), WorkOwed());

    private static bool BeforeFirstSpawn() =>
        RoadLifecycleManager.HoldsTheNetwork && RoadLifecycleManager.HostHasScreen && Game.instance != null &&
        Player.m_localPlayer == null && Game.instance.m_firstSpawn && Game.instance.WaitingForRespawn();

    // A network whose queue is not built yet (its first Tick is still to come) is owed work too.
    private static bool WorkOwed()
    {
        if (s_faults.IsPaused || !RoadLifecycleManager.WritesTheNetwork) return false;
        int version = RoadSpatialGrid.RoadNetworkVersion;
        return version != 0 && (version != s_version || s_next < s_queue.Count || s_requests.Count > 0);
    }

    /// <summary>
    /// For the loading screen while the bake holds the first spawn: zones written, of those that take writing. Only the
    /// generated zones take time (the rest are left to their generation and pass in a moment), so they alone are counted:
    /// the bar would otherwise race to the end and wait there. A zone waiting on its terrain is still to write.
    /// </summary>
    internal static (int written, int total) LoadScreenProgress()
    {
        int left = 0;
        ZoneSystem zones = ZoneSystem.instance;
        if (zones != null)
        {
            for (int i = s_next; i < s_queue.Count; i++)
                if (zones.IsZoneGenerated(s_queue[i])) left++;
            foreach (Vector2s zone in s_requests.Waiting)
                if (zones.IsZoneGenerated(zone)) left++;
        }
        if (left > s_loadScreenTotal) s_loadScreenTotal = left;
        return (s_loadScreenTotal - left, s_loadScreenTotal);
    }

    /// <summary>The host's player has spawned (Game.SpawnPlayer; the game clears m_firstSpawn after it): on the first
    /// spawn, what the loading screen took and what the in-world slices have left.</summary>
    public static void OnSpawn(Game game)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !game.m_firstSpawn) return;
        s_loadScreen.Release();
        if (s_version == 0) return;
        DevBuild.Note(ref s_busyAtSpawn, s_busyMs);
        int pending = Pending();
        // Wall time: game time crawls through a frame the bake holds long (Unity caps each frame's step).
        DevBuild.Say($"[BAKE] first spawn {s_wall.Elapsed.TotalSeconds:F1} s after the bake started: {s_busyMs:F0} ms of bake before it " +
                    $"({s_heldMs:F0} ms of it holding the spawn); {pending} zone(s) pending for the in-world slices");
    }

    /// <summary>Every frame (ZoneSystem.Update postfix): work the queue for a slice of the frame (a larger one while the
    /// host's first spawn waits for it, <see cref="ServerBakeLoadScreen"/>).</summary>
    public static void Tick()
    {
        try
        {
            if (!RoadLifecycleManager.HoldsTheNetwork || ZoneSystem.instance == null || ZDOMan.instance == null || ZNetScene.instance == null)
                return;
            if (s_faults.IsPaused)
                return;
            ProbePeers();
            if (!RoadLifecycleManager.WritesTheNetwork)
                return;
            int version = RoadSpatialGrid.RoadNetworkVersion;
            if (version == 0)
                return;
            // A new network (loaded, generated, or regenerated by a command)
            // replaces whatever was queued for the old one.
            if (version != s_version)
            {
                RoadSpatialGrid.ZoneSet? changed = s_version == 0 ? null : RoadSpatialGrid.ZonesChangedSince(s_version);
                if (changed == null) Enqueue(version);
                else EnqueueAppend(version, changed);
            }
            // Zones owed their clearing with no change to the network (a structure built once its ground was known, a
            // zone generated without the road's test): queued as an append's are, and the live rock pass looks at those near them again.
            if (VegetationClearing.TakeReached() is { } reached)
            {
                int added = s_requests.Admit(s_queue, s_next, reached, s_ghostRepair.Holds);
                s_counts.Zones += added;
                if (added > 0) s_finished = false;
                RoadRockClearing.LookAgain(reached);
            }
            RunSlice();
        }
        catch (Exception ex)
        {
            s_faults.Pause(ex);
            Log.LogError($"[BAKE] queue paused after an error; ghost generation remains enabled. " +
                         $"Fix the cause, then restart the game or server: {ex}");
        }
    }

    /// <summary>
    /// A zone is being generated for a remote peer and its vegetation has just
    /// been placed: the heightmap is still alive, the zone root about to go.
    /// Write the zone's compiler now.
    /// </summary>
    public static void OnGhostZoneGenerated(Vector2s zone, Heightmap hmap, RoadRules rules)
    {
        try
        {
            if (!RoadLifecycleManager.WritesTheNetwork || hmap == null || ZDOMan.instance == null ||
                RoadSpatialGrid.RoadNetworkVersion == 0)
                return;
            List<RoadSpatialGrid.RoadPoint> roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zone);
            if (!RoadTerrainModifier.OwesWrite(zone, roadPoints))
            {
                // No road here, but a rock of this zone can reach over the road
                // next door, and this is the only time the server has it. No
                // terrain is owed, so a fault here is not a repair.
                try { s_counts.GhostRocks += ClearGhostRocks(zone, rules, settle: false); }
                catch (Exception ex) { Log.LogError($"[BAKE] zone {zone} (generated for a peer, no road): rocks: {ex}"); }
                return;
            }

            if (s_faults.IsQuarantined(zone))
                return;

            var clock = Stopwatch.StartNew();
            WriteResult result;
            bool created = false;
            int bytes = 0;
            result = WriteOnGhostTerrain(zone, hmap, out created, out bytes);
            s_counts.GhostMs += clock.Elapsed.TotalMilliseconds;
            if (result == WriteResult.Failed)
            {
                s_counts.GhostFailed++;
                // Vanilla will finish generating this zone regardless, after
                // which nothing would look at it again this session.
                s_ghostRepair.Record(zone);
            }
            else if (result == WriteResult.NothingToWrite)
                s_counts.NothingToWrite++;
            else if (created)
                s_counts.GhostCreated++;
            else
                s_counts.GhostRewritten++;
            s_counts.Bytes += bytes;
            if (roadPoints.Count == 0 && result != WriteResult.Failed) s_counts.WalksOnly++;
            // A zone written for its laid walks alone moved no ground: nothing of it to settle, as before it was written.
            int rocks = ClearGhostRocks(zone, rules, settle: roadPoints.Count > 0);
            s_counts.GhostRocks += rocks;
            DevBuild.Say($"[BAKE] zone {zone} (generated for a peer): {result}, " +
                         $"{bytes} bytes, {rocks} rock(s) cleared, {clock.Elapsed.TotalMilliseconds:F1} ms");
        }
        catch (Exception ex)
        {
            s_counts.GhostFailed++;
            s_ghostRepair.Record(zone);
            Log.LogError($"[BAKE] zone {zone} (generated for a peer): {ex}");
        }
    }

    /// <summary>
    /// Rocks clipping the road in a zone generated for a remote peer, cleared
    /// carved while the zone's objects still exist: the
    /// server never loads that zone, so the automatic pass that clears loaded
    /// zones never sees it, and a player without the mod has no pass at all.
    /// </summary>
    private static int ClearGhostRocks(Vector2s zone, RoadRules rules, bool settle = true)
    {
        RoadRockCarve.GhostSpawned = ZoneSystem.instance.m_tempSpawnedObjects;
        try
        {
            long sync = DevBuild.Began;
            Physics.SyncTransforms();
            // What a client would do next: StaticPhysics drops an object onto
            // the ground, and the road cut has just lowered it (the ghost
            // heightmap was rebuilt with the road terrain written above), so a
            // rock beside a cut falls into the road on the client, where
            // nothing would carve it. Settle it here and save where it lands.
            // A zone with no road of its own has no cut: nothing is moved there.
            float drop = 0f;
            int settled = settle ? SettleGhostObjects(zone, out drop) : 0;
            if (settled > 0) Physics.SyncTransforms();
            DevBuild.AddTime(ref RoadRockStats.SyncTicks, sync);
            s_counts.GhostSettled += settled;
            if (settled > 0)
                DevBuild.Say($"[BAKE] zone {zone} (generated for a peer): {settled} object(s) settled onto the graded ground, the largest move {drop:F2} m");
            // Its rocks may reach past its corners (a rock1_mountain is ~30 m
            // across): the road points under any of them are probed, in
            // whichever zone they lie.
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            float radius = GhostRockReach(centre);
            return ServerBakePlanner.ProbeGhostRocks(centre, radius, settle, () =>
            {
                RoadRockProbe.RunPass(centre, radius, null, out int cleared, rules);
                DevBuild.Say($"[BAKE] zone {zone} (generated for a peer): {RoadRockProbe.LastSaid}");
                return cleared;
            });
        }
        finally { RoadRockCarve.GhostSpawned = null; }
    }

    /// <summary>
    /// Rocks clipping the road in a generated zone the server does not have
    /// loaded, cleared once per zone and network with its vegetation. A zone
    /// generated before its road (a road or staircase appended later, a new
    /// network) never had the pass a zone generated for a peer gets, and on a
    /// dedicated server no client clears rocks. The zone's terrain, its saved
    /// compiler and its clearable rocks are brought alive from their data, as
    /// generation has them, carved, and taken down
    /// again, leaving their data. False, with nothing done, when the zone's
    /// terrain is not ready (the caller sends the zone round the queue again).
    /// <para>A rock's carve is a frame's work of its own: they are carved while the slice's budget lasts, one at least, and the
    /// rest when the zone comes back (<paramref name="more"/>), judged again as it then stands. A zone comes back no more often
    /// than it had rocks to carve at first (<see cref="s_carves"/>), and its last try carves all that is left.</para>
    /// </summary>
    private static bool ClearSavedRocks(Vector2s zone, List<(ZDO zdo, GameObject prefab)> rocks, out int cleared, out bool more, RoadRules rules)
    {
        cleared = 0;
        more = false;
        var clock = Stopwatch.StartNew();
        double mark = 0;
        // Asked again right before the terrain is made: Heightmap.Generate would otherwise wait on the main thread
        // (HeightmapBuilder.RequestTerrainSync) for terrain the builder evicted since the zone was first asked. The
        // builder's thread can still evict it between this answer and Generate, so a short wait stays possible, if rare.
        if (AskTerrain(zone) != ServerBakeBuilderRequests.Answer.Ready) return false;
        GameObject? root = null, compiler = null;
        var alive = new List<GameObject>();
        var broughtVegetation = new List<(ZDO zdo, long owner, uint data)>();
        var later = new List<RoadRockProbe.PendingCarve>();
        try
        {
            root = Object.Instantiate(ZoneSystem.instance.m_zonePrefab, ZoneSystem.GetZonePos(zone), Quaternion.identity);
            Heightmap? hmap = root.GetComponentInChildren<Heightmap>();
            if (hmap == null || !EnsureGenerated(hmap)) return true;
            DevBuild.Note(ref s_step.Reused, s_handedBack != null && hmap.m_buildData == s_handedBack);
            DevBuild.Lap(ref s_step.RocksTerrain, ref mark, clock.Elapsed.TotalMilliseconds);
            List<ZDO> saved = RoadTerrainModifier.SavedTerrainCompilers(zone);
            if (saved.Count == 1)
            {
                // The ground as the players have it, road cut included: the carve judges what stands on it.
                compiler = BringSavedAlive(saved[0], hmap.m_terrainCompilerPrefab, takeOwner: false);
                hmap.Regenerate();
            }
            DevBuild.Lap(ref s_step.RocksCompiler, ref mark, clock.Elapsed.TotalMilliseconds);
            foreach (var (zdo, prefab) in rocks)
                if (BringSavedAlive(zdo, prefab) is GameObject go) alive.Add(go);
            Physics.SyncTransforms();
            // The vegetation standing over those rocks with them, as generation has the zone's objects all alive for its pass,
            // so a rock removed whole takes what rests on it here too (RoadRockProbe.TakeWhatRestsOn). Each is put back as saved
            // when released: its owner as it was, its data untouched (counted if not).
            foreach (var (zdo, prefab) in FindSavedVegetationOn(zone, alive))
            {
                long owner = zdo.GetOwner();
                uint data = zdo.DataRevision;
                if (BringSavedAlive(zdo, prefab) is GameObject go) { alive.Add(go); broughtVegetation.Add((zdo, owner, data)); }
            }
            DevBuild.Lap(ref s_step.RocksAlive, ref mark, clock.Elapsed.TotalMilliseconds);
            DevBuild.Note(ref s_step.RocksCount, alive.Count);
            RoadRockCarve.GhostSpawned = alive;
            Physics.SyncTransforms();
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            RoadRockProbe.RunPass(centre, RoadRockPolicy.OwnRockReach(centre, alive, RoadRockCarve.FracturedFrom()), later, out cleared, rules);
            if (s_carves.zone != zone) s_carves = (zone, later.Count);
            double budget = s_carves.left <= 1 ? double.PositiveInfinity : ServerBakeLoadScreen.SliceBudgetMs(HoldsFirstSpawn, FrameBudgetMs);
            int carved = 0, tried = 0;
            while (tried < later.Count && RoadRockPolicy.CarvesMoreThisFrame(carved, clock.Elapsed.TotalMilliseconds, budget))
                if (RoadRockProbe.CarveDeferred(later[tried++], rules) is RoadRockProbe.DeferredOutcome.Carved or RoadRockProbe.DeferredOutcome.RemovedWhole)
                    carved++;
            cleared += carved;
            more = tried < later.Count;
            s_carves = more ? (zone, s_carves.left - 1) : default;
            DevBuild.Lap(ref s_step.RocksProbe, ref mark, clock.Elapsed.TotalMilliseconds);
            DevBuild.Say($"[BAKE] zone {zone} (saved rocks): {RoadRockProbe.LastSaid}");
            return true;
        }
        finally
        {
            RoadRockCarve.GhostSpawned = null;
            // A rock removed whole has gone with its data; a carved one leaves its copy in the list.
            foreach (GameObject go in alive)
                if (go != null) Release(go, bound: true);
            if (compiler != null) Release(compiler, bound: true, releaseCompiler: false);
            if (root != null) Object.DestroyImmediate(root);
            int taken = 0, changed = 0;
            foreach (var (zdo, owner, data) in broughtVegetation)
            {
                // Gone with its rock: its data went with it.
                if (ZDOMan.instance.GetZDO(zdo.m_uid) != zdo) { taken++; continue; }
                if (zdo.GetOwner() != owner) zdo.SetOwner(owner);
                if (zdo.DataRevision != data) changed++;
            }
            if (broughtVegetation.Count > 0)
                DevBuild.Say($"[BAKE] zone {zone} (saved rocks): {broughtVegetation.Count} saved vegetation over its rocks brought alive, {taken} gone with a rock, {changed} kept with its data changed");
            DevBuild.Lap(ref s_step.RocksRelease, ref mark, clock.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>The zone's saved world vegetation standing over one of <paramref name="rocks"/>
    /// (ServerBakePlanner.BringsVegetationAlive), each with its prefab.</summary>
    private static List<(ZDO zdo, GameObject prefab)> FindSavedVegetationOn(Vector2s zone, List<GameObject> rocks)
    {
        var found = new List<(ZDO zdo, GameObject prefab)>();
        var bodies = new List<Bounds>();
        foreach (GameObject rock in rocks)
        {
            Collider[] parts = rock.GetComponentsInChildren<Collider>();
            if (parts.Length == 0) continue;
            Bounds body = parts[0].bounds;
            foreach (var part in parts) body.Encapsulate(part.bounds);
            bodies.Add(body);
        }
        if (bodies.Count == 0) return found;
        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
        HashSet<string> vegetation = RoadRockProbe.Vegetation();
        foreach (ZDO zdo in zdos)
        {
            if (ZNetScene.instance.m_instances.ContainsKey(zdo)) continue;
            GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            if (prefab != null && ServerBakePlanner.BringsVegetationAlive(prefab.name, PlayerChanges.IsPlayers(zdo), vegetation,
                    RoadRockCarve.FracturedFrom(), zdo.GetPosition(), bodies))
                found.Add((zdo, prefab));
        }
        return found;
    }

    /// <summary>The zone's saved clearable rocks (ServerBakePlanner.BringsRockAlive), each with its prefab.</summary>
    private static List<(ZDO zdo, GameObject prefab)> FindSavedRocks(Vector2s zone)
    {
        var clock = Stopwatch.StartNew();
        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
        var rocks = new List<(ZDO zdo, GameObject prefab)>();
        foreach (ZDO zdo in zdos)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            if (prefab != null && ServerBakePlanner.BringsRockAlive(prefab.name, PlayerChanges.IsPlayers(zdo), RoadRockCarve.FracturedFrom()))
                rocks.Add((zdo, prefab));
        }
        DevBuild.Note(ref s_step.RocksFind, s_step.RocksFind + clock.Elapsed.TotalMilliseconds);
        return rocks;
    }

    /// <summary>
    /// Whether the saved-rock pass can make the zone's terrain now without waiting on the game's builder: the terrain
    /// write's build data is handed back first, then the game is asked as the terrain
    /// write asks it (asking starts the build). Not ready: the zone comes back through the queue, as a terrain write does.
    /// </summary>
    private static ServerBakeBuilderRequests.Answer RockTerrainReady(Vector2s zone)
    {
        DevBuild.Note(ref s_step.Queue, BuilderQueue());
        HandBackKeptBuild(zone);
        return AskTerrain(zone);
    }

    // ---- one zone's main-thread time per step, and the terrain write's build data kept for the rock pass ----

    /// <summary>One zone's main-thread time per step, for the [BAKE] steps debug line.</summary>
    private struct StepTimes
    {
        public double Terrain, Vegetation, RocksFind, RocksTerrain, RocksCompiler, RocksAlive, RocksProbe, RocksRelease;
        public int RocksCount, Queue;
        public bool Reused;
    }

    private static StepTimes s_step;

    // The rock pass's temporary terrain reuses the build data the zone's terrain write took from the game's builder
    // (ServerBakeKeptBuild), instead of asking for it again.
    private static readonly ServerBakeKeptBuild<HeightmapBuilder.HMBuildData> s_keptBuild = new();
    /// <summary>The kept data while it sits on the builder's ready list, taken back off at the end of the zone if unused.</summary>
    private static HeightmapBuilder.HMBuildData? s_handedBack;

    /// <summary>The terrain write made the zone's terrain: keep the data it was made from for the zone's rock pass.</summary>
    private static void KeepBuildData(Vector2s zone, Heightmap hmap)
    {
        s_keptBuild.Keep(zone, hmap.m_buildData);
    }

    /// <summary>Put the kept data back among the builder's ready data, where the next Heightmap.Generate for the zone
    /// takes it the game's own way (corner biomes included); only data the game itself matches to this zone's terrain
    /// (HMBuildData.IsEqual, as RequestTerrain matches it), so it can never serve another zone.</summary>
    private static void HandBackKeptBuild(Vector2s zone)
    {
        HeightmapBuilder.HMBuildData? data = s_keptBuild.Take(zone);
        Heightmap? template = ZoneTemplate();
        HeightmapBuilder? builder = HeightmapBuilder.instance;
        if (data == null || template == null || builder == null || builder.m_lock == null || WorldGenerator.instance == null ||
            data.m_baseHeights == null || !data.IsEqual(ZoneSystem.GetZonePos(zone), template.m_width, template.m_scale,
                template.IsDistantLod, WorldGenerator.instance))
            return;
        lock (builder.m_lock)
            ServerBakeKeptBuild<HeightmapBuilder.HMBuildData>.HandBack(builder.m_ready, data);
        s_handedBack = data;
    }

    /// <summary>The end of a zone (or of the world): whatever was kept goes, and a hand-back nothing used comes back
    /// off the builder's ready list.</summary>
    private static void DropKeptBuild()
    {
        s_keptBuild.Drop();
        HeightmapBuilder.HMBuildData? data = s_handedBack;
        s_handedBack = null;
        HeightmapBuilder? builder = data != null ? HeightmapBuilder.instance : null;
        if (data == null || builder == null || builder.m_lock == null) return;
        lock (builder.m_lock)
            ServerBakeKeptBuild<HeightmapBuilder.HMBuildData>.Withdraw(builder.m_ready, data);
    }

    /// <summary>Zones the game's builder still has to build (each one a sync request waits behind).</summary>
    private static int BuilderQueue()
    {
        HeightmapBuilder builder = HeightmapBuilder.instance;
        if (builder == null || builder.m_lock == null) return -1;
        lock (builder.m_lock)
            return builder.m_toBuild.Count;
    }

    [Conditional(DevBuild.Symbol)]
    private static void LogSteps(Vector2s zone, double total)
    {
        StepTimes t = s_step;
        DevBuild.Say(System.FormattableString.Invariant(
            $"[BAKE] steps {zone}: {total:F1} ms = terrain {t.Terrain:F1}, vegetation {t.Vegetation:F1}, rocks: find {t.RocksFind:F1}, terrain {t.RocksTerrain:F1} ({(t.Reused ? "kept build" : "builder asked")}, builder queue {t.Queue}), compiler {t.RocksCompiler:F1}, {t.RocksCount} alive {t.RocksAlive:F1}, probe {t.RocksProbe:F1}, release {t.RocksRelease:F1}"));
    }

    /// <summary>How far round the zone's centre its clearable rocks reach, road width included (never under RoadRockPolicy.ZoneCornerReach).</summary>
    private static float GhostRockReach(Vector3 centre) =>
        RoadRockPolicy.OwnRockReach(centre, ZoneSystem.instance.m_tempSpawnedObjects, RoadRockCarve.FracturedFrom());

    /// <summary>
    /// Move this zone's freshly spawned StaticPhysics objects where the game
    /// would (RoadRockClearing.FallTarget), transform and saved position both.
    /// </summary>
    private static int SettleGhostObjects(Vector2s zone, out float largest)
    {
        largest = 0f;
        int moved = 0;
        foreach (var go in ZoneSystem.instance.m_tempSpawnedObjects)
        {
            if (go == null) continue;
            var physics = go.GetComponent<StaticPhysics>();
            if (physics == null || !RoadRockClearing.FallTarget(physics, out float y)) continue;
            Vector3 p = go.transform.position;
            largest = Mathf.Max(largest, FloatBits.Abs(p.y - y));
            p.y = y;
            go.transform.position = p;
            var view = go.GetComponent<ZNetView>();
            if (view != null && view.GetZDO() != null) view.GetZDO().SetPosition(p);
            moved++;
        }
        SayGhostGround(zone);
        return moved;
    }

    /// <summary>For the first zones: how far the ground under the zone's road points is from the road's own height (Src/Debug).</summary>
    static partial void SayGhostGround(Vector2s zone);

    /// <summary>Compact server terrain-bake progress summary for status reporting (zones settled, total road zones, zones still pending, and pause state).</summary>
    internal static (int Done, int Total, int Pending, bool Paused, string? PauseReason) ProgressSummary()
    {
        Counts c = s_counts;
        int pending = Pending();
        int done = Math.Max(0, c.Zones - pending);
        return (done, c.Zones, pending, s_faults.IsPaused, s_faults.IsPaused ? s_faults.PauseReason : null);
    }

    public static string StatusLine()
    {
        Counts c = s_counts;
        int pending = Pending();
        return $"network {s_version}, {c.Zones} zones: {c.Created} compilers created, {c.Rewritten} saved ones written, " +
               $"{c.LiveWritten} written through a live compiler, " +
               $"{c.Current} already current, {c.Ungenerated} left to generation, " +
               $"{c.BeforeNetwork} explored before the network (left as they are), {c.Loaded} loaded here without one, " +
               $"{c.Duplicates} with duplicate compilers, {c.NothingToWrite} with nothing to write, {c.Failed} failed, " +
               $"{c.WalksOnly} of those written for their laid walks alone (no road point), " +
               $"{s_ghostRepair.Count} deferred, {pending} pending ({s_requests.Count} of {s_requests.Max} terrain requests waiting in the game's builder); bridge pieces into {c.BridgeZones} zones; " +
               $"vegetation removed from {c.VegetationZones} zones ({c.VegetationRemoved} objects, {c.VegetationTurned} logs turned off the road), {c.SavedRocks} rock(s) cleared; {c.Bytes / 1024} KiB written; " +
               $"{s_busyMs / 1000.0:F1} s of frame time over {s_wall.Elapsed.TotalSeconds:F1} s. " +
               $"Generated for peers: {c.GhostCreated} compilers created, {c.GhostRewritten} saved ones written, " +
               $"{c.GhostFailed} failed ({s_ghostRepair.RepairCount} awaiting repair), {c.GhostRocks} rock(s) cleared, {c.GhostSettled} object(s) settled, {c.GhostMs:F0} ms; " +
               $"{s_faults.Count} zone exception(s); queue " +
               (s_faults.IsPaused
                   ? $"paused ({s_faults.PauseReason}); fix the cause, then restart the game or server"
                   : s_faults.Count > 0 ? "enabled; stopped zones need the game or server restarted after fixing the cause" : "enabled");
    }

    /// <summary>Zones still to work: the rest of the queue and the zones waiting on their terrain outside it.</summary>
    private static int Pending() => Math.Max(0, s_queue.Count - s_next) + s_requests.Count;

    private static void Enqueue(int version)
    {
        Reset();
        s_version = version;
        // The per-zone clear areas are cached for the world; a new network
        // (regenerated in a running session) must not be cleared, or
        // generated, with the old one's.
        RoadClearAreaManager.ClearCache();
        HashSet<Vector2s> zones = ServerBakePlanner.NetworkZones(out int roadZones);
        s_queue.AddRange(zones);
        // Nearest the connected players first, so the zones they stand in are written and cleared first; the world centre,
        // where players start, when nobody is connected.
        List<(float x, float z)> references = RoadRockPolicy.PlayerReferences();
        RoadRockPolicy.SortNearestFirst(s_queue, zone =>
        {
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            return RoadRockPolicy.NearestReferenceDistanceSquared(references, centre.x, centre.z);
        });
        s_counts.Zones = s_queue.Count;
        s_wall.Start();
        s_nextProgress = Time.time + ProgressEverySeconds;
        int walksOnly = 0;
        foreach (Vector2s zone in StructurePlans.ZonesWithLaidWalks())
            if (RoadSpatialGrid.GetRoadPointsInZone(zone).Count == 0) walksOnly++;
        Log.LogInfo($"[BAKE] road network {version}: {s_queue.Count} zones carry roads or bridges or their vegetation reaches a walk " +
                    $"({roadZones} with road terrain, {walksOnly} more with laid walks to paint under); writing the generated ones that lack them");
    }

    /// <summary>
    /// A manual road was appended: the same network, so zones given up or stopped stay so, and only the zones its
    /// committed scope reaches (RoadSpatialGrid.ZonesChangedSince: its road points' zones and its structures') are owed,
    /// a zone worked already included, each queued once (ServerBakeBuilderRequests.Admit).
    /// </summary>
    private static void EnqueueAppend(int version, RoadSpatialGrid.ZoneSet zones)
    {
        s_version = version;
        RoadClearAreaManager.ClearCache();
        s_ghostRepair.WakeDeferred(zones);
        foreach (Vector2s zone in zones)
            s_appendClearImmediate.Add(zone);
        int added = s_requests.Admit(s_queue, s_next, zones, s_ghostRepair.Holds);
        s_counts.Zones += added;
        s_finished = false;
        Log.LogInfo($"[BAKE] road network {version} (appended): {zones.Count} zones owed the addition, {added} queued");
    }

    private static void RunSlice()
    {
        if (RoadTerrainModifier.WroteLoadedZone && !HoldsFirstSpawn) return;
        float now = Time.time;

        // One drain for the one scheduler: a zone comes back when it is due and
        // generated, whatever it waited for; nothing revives a given-up zone.
        if (s_ghostRepair.Count > 0 && now >= s_nextRepairCheck)
        {
            s_nextRepairCheck = now + 1f;
            List<Vector2s> ready = s_ghostRepair.TakeReady(
                zone => ZoneSystem.instance.IsZoneGenerated(zone), now);
            foreach (Vector2s zone in ready)
            {
                s_queue.Add(zone);
                s_finished = false;
                // A repair always leaves a line in the log; a zone that only waited (its owner near) is no failure.
                if (s_ghostRepair.IsRepair(zone))
                    Log.LogInfo($"[BAKE] zone {zone}: handed back to the queue after a failed write " +
                                $"({s_ghostRepair.FailedWrites(zone)} so far)");
                else
                    DevBuild.Say($"[BAKE] zone {zone}: handed back to the queue after a deferral");
            }
        }

        if (s_next < s_queue.Count || s_requests.Count > 0)
        {
            bool held = HoldsFirstSpawn;
            double budgetMs = ServerBakeLoadScreen.SliceBudgetMs(held, FrameBudgetMs);
            var slice = Stopwatch.StartNew();
            // The zones waiting on their terrain first, then the queue while a request is free (ServerBakeBuilderRequests
            // owns the order): a zone whose terrain is still building waits outside the queue, and one the cap refuses
            // stays where it is for the next slice.
            s_requests.RunSlice(s_queue, ref s_next, TryZone, () => slice.Elapsed.TotalMilliseconds < budgetMs);
            s_busyMs += slice.Elapsed.TotalMilliseconds;
            if (held)
                s_heldMs += slice.Elapsed.TotalMilliseconds;
            if (s_next > 4096 && s_next * 2 > s_queue.Count)
            {
                s_queue.RemoveRange(0, s_next);
                s_next = 0;
            }
        }

        // Repairs still owed an answer are unfinished work: saying "done" over
        // the top of them is how an unresolved zone went unnoticed.
        bool idle = s_next >= s_queue.Count && s_requests.Count == 0;
        if (idle && s_ghostRepair.Count == 0)
        {
            if (!s_finished)
            {
                s_finished = true;
                s_wall.Stop();
                Log.LogInfo((s_faults.Count == 0 ? "[BAKE] done: " : "[BAKE] incomplete: ") + StatusLine());
                DevBuild.Say($"[BAKE] frame time: {s_heldMs:F0} ms behind the loading screen, " +
                            (s_busyAtSpawn < 0 ? "no spawn yet" : $"{s_busyMs - s_busyAtSpawn:F0} ms after the first spawn"));
            }
        }
        else if (now >= s_nextProgress)
        {
            s_nextProgress = now + ProgressEverySeconds;
            DevBuild.Say((idle ? "[BAKE] waiting: " : "[BAKE] progress: ") + StatusLine());
        }

        // Zones generated for peers keep coming after the queue is done; say
        // so now and then, only when something changed.
        int ghost = s_counts.GhostCreated + s_counts.GhostRewritten + s_counts.GhostFailed;
        if (s_finished && ghost != s_loggedGhost && now >= s_nextGhostLog)
        {
            s_loggedGhost = ghost;
            s_nextGhostLog = now + GhostLogEverySeconds;
            DevBuild.Say($"[BAKE] generated for peers so far: {s_counts.GhostCreated} compilers created, " +
                        $"{s_counts.GhostRewritten} saved ones written, {s_counts.GhostFailed} failed, " +
                        $"{s_counts.GhostMs:F0} ms");
        }
    }

    /// <summary>One zone through the fault guard; true when it comes back for its terrain (waiting on the build, or
    /// refused a request by the cap).</summary>
    private static bool TryZone(Vector2s zone)
    {
        if (s_faults.TryProcessZone(zone, () => ProcessZone(zone, RoadRules.OfNetwork), s_ghostRepair, out Outcome outcome, out Exception? error))
            return outcome is Outcome.TerrainNotReady or Outcome.More;
        // Stopped (now or earlier): never back for its terrain, so whatever request it held is free.
        s_requests.Release(zone);
        if (error != null)
            Log.LogError($"[BAKE] zone {zone}: stopped after an exception; other zones continue. " +
                         $"Fix the cause, then restart the game or server: {error}");
        return false;
    }

    private static Outcome ProcessZone(Vector2s zone, RoadRules rules)
    {
        ZoneSystem zs = ZoneSystem.instance;
        bool generated = zs.IsZoneGenerated(zone);
        bool loadedHere = zs.m_zones.ContainsKey(zone);
        s_step = default;
        DropKeptBuild();
        var clock = Stopwatch.StartNew();
        Outcome result = Outcome.Done;
        try
        {
            bool immediate = s_appendClearImmediate.Contains(zone);
            Outcome terrain = ProcessTerrain(zone, generated, loadedHere, rules);
            s_step.Terrain = clock.Elapsed.TotalMilliseconds;
            if (terrain == Outcome.NotInPlace)
            {
                s_ghostRepair.PendingWorkDone(zone);
                if (!s_ghostRepair.Holds(zone)) s_appendClearImmediate.Remove(zone);
                return Outcome.Done;
            }
            bool terrainDone = terrain == Outcome.Done;
            if (!ServerBakePlanner.RunsClearingAfterTerrain(terrainDone, terrain == Outcome.Waiting, immediate))
                return result = terrain;
            // A long write fills its frame: the clearing, terrain of its own to make, waits for the next.
            if (terrainDone && s_step.Terrain >= ServerBakeLoadScreen.SliceBudgetMs(HoldsFirstSpawn, FrameBudgetMs) && s_clearedNext != zone)
            {
                s_clearedNext = zone;
                return result = Outcome.More;
            }
            if (terrainDone) s_clearedNext = null;
            Outcome vegetation = ProcessVegetation(zone, generated, loadedHere, rules, waitForPlayer: !immediate, retirePending: terrainDone);
            if (vegetation == Outcome.Done) s_appendClearImmediate.Remove(zone);
            double total = clock.Elapsed.TotalMilliseconds;
            if (total >= 5.0) LogSteps(zone, total);
            return result = !terrainDone && vegetation == Outcome.Done ? terrain : vegetation;
        }
        finally
        {
            // The kept build data is this zone's alone: never carried to the next one, nor left on the builder's list.
            DropKeptBuild();
            // Finished with the builder unless it is waiting on its terrain: it took its data, gave up, went elsewhere
            // (a deferral, a repair, a fault), or never needed terrain. Its request slot is free.
            if (result != Outcome.TerrainNotReady) s_requests.Release(zone);
        }
    }

    /// <summary>One more try at a zone whose terrain the game is still building; false once it is not worth another.</summary>
    private static bool WaitsForTerrain(Vector2s zone)
    {
        int tries = s_notReady.TryGetValue(zone, out int t) ? t + 1 : 1;
        s_notReady[zone] = tries;
        return tries < MaxNotReadyTries;
    }

    private static Outcome ProcessTerrain(Vector2s zone, bool generated, bool loadedHere, RoadRules rules)
    {
        var spawning = Stopwatch.StartNew();
        // Bridge pieces need no terrain: a generated zone the server does not
        // have loaded gets them as ZDOs now. (Ungenerated zones get them when
        // generated, loaded ones from the zone-spawn hook.)
        if (generated && !loadedHere && StructurePlans.PlanFor(zone) != null &&
            StructurePlacement.SpawnGhostInZone(zone, rules) > 0)
        {
            s_counts.BridgeZones++;
            // Pieces enough to fill the frame: the terrain under them waits for the next (they are out, so it comes back to less).
            if (spawning.Elapsed.TotalMilliseconds >= ServerBakeLoadScreen.SliceBudgetMs(HoldsFirstSpawn, FrameBudgetMs)) return Outcome.More;
        }

        // Terrain has spent its attempts on this zone for this network: stop
        // without touching the ledger (a vegetation deferral must not hand it
        // fresh attempts). Only a new network, or the zone resolved, lifts this.
        if (s_ghostRepair.HasGivenUp(zone))
            return Outcome.NotInPlace;

        List<RoadSpatialGrid.RoadPoint> roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zone);
        bool owesWrite = RoadTerrainModifier.OwesWrite(zone, roadPoints);
        bool pendingRevert = RoadTerrainModifier.HasPendingTerrainRevert(zone);
        if (!owesWrite && !pendingRevert)
        {
            // Nothing to write here at all, so nothing is owed to it either.
            s_ghostRepair.Succeeded(zone);
            return Outcome.Done;
        }
        // Written for its laid walks alone (RoadTerrainModifier.OwesWrite): counted once its write is in.
        bool walksOnly = owesWrite && roadPoints.Count == 0;

        List<ZDO> saved = RoadTerrainModifier.SavedTerrainCompilers(zone);
        if (!owesWrite && pendingRevert && saved.Count == 0)
        {
            RoadTerrainModifier.ClearPendingTerrainRevert(zone);
            s_ghostRepair.Succeeded(zone);
            return Outcome.Done;
        }
        ServerBakePlanner.Action action = ServerBakePlanner.Decide(
            s_version, generated, NetworkCutoff.Excludes(zone), loadedHere, Describe(saved, zone), ZDOMan.GetSessionID());
        switch (action)
        {
            case ServerBakePlanner.Action.LeaveToGeneration:
                s_counts.Ungenerated++;
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.Done;
            case ServerBakePlanner.Action.GeneratedBeforeNetwork:
                s_counts.BeforeNetwork++;
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.Done;
            case ServerBakePlanner.Action.LeaveToLiveZone:
                s_counts.Loaded++;
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.Done;
            case ServerBakePlanner.Action.WriteLiveCompiler:
            {
                // The zone is live here and already has a compiler: write
                // through that one. Raising the saved ZDO on a temporary
                // terrain would put a second compiler in a zone that has one,
                // and the game destroys "another terrain compiler in this
                // area" on sight. Anything that stops the write leaves the
                // zone pending rather than counted as done.
                TerrainComp? live = TerrainComp.FindTerrainCompiler(ZoneSystem.GetZonePos(zone));
                if (live == null || live.m_hmap == null || live.m_nview == null || !live.m_nview.IsValid())
                {
                    // Its compiler is not up yet: a prerequisite, not a failure.
                    Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                    return Outcome.Waiting;
                }
                if (!RoadTerrainModifier.TakeIfReleased(live.m_nview))
                {
                    // Somebody else's to write; ours only once they let go.
                    Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                    return Outcome.Waiting;
                }
                RoadTerrainModifier.LastWriteOutcome = RoadTerrainModifier.WriteOutcome.None;
                RoadTerrainModifier.BakeRoadTerrain(zone, live.m_hmap, live);
                ServerBakePlanner.WriteReport report = ServerBakePlanner.ReportOf(RoadTerrainModifier.CarriesCurrentRoads(live), RoadTerrainModifier.LastWriteOutcome);
                if (report == ServerBakePlanner.WriteReport.Written)
                {
                    s_counts.LiveWritten++;
                    if (walksOnly) s_counts.WalksOnly++;
                    Resolve(zone, action, ServerBakePlanner.WriteReport.Written);
                    return Outcome.Done;
                }
                if (report == ServerBakePlanner.WriteReport.NothingToWrite)
                {
                    s_counts.NothingToWrite++;
                    if (walksOnly) s_counts.WalksOnly++;
                    Resolve(zone, action, ServerBakePlanner.WriteReport.NothingToWrite);
                    return Outcome.Done;
                }
                // A write WAS tried here and left no stamp. That spends an
                // attempt like any other failed write; without that, a live
                // compiler that never takes the roads is retried forever.
                Log.LogWarning($"[BAKE] zone {zone}: its live terrain compiler did not take the roads");
                s_counts.Failed++;
                // Resolve spends the attempt AND schedules the retry. Adding a
                // wait of our own here is what gave the zone two schedulers,
                // and left one of them alive after the budget was gone.
                Resolve(zone, action, ServerBakePlanner.WriteReport.Failed);
                return Outcome.NotInPlace;
            }
            case ServerBakePlanner.Action.AlreadyCurrent:
                s_counts.Current++;
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.Done;
            case ServerBakePlanner.Action.DuplicateCompilers:
                s_counts.Duplicates++;
                Log.LogWarning($"[BAKE] zone {zone}: {saved.Count} terrain compilers saved; " +
                               "left alone rather than write one and leave the other to fight it");
                // Terminal: the queue will refuse this zone the same way every
                // time, so a repair waiting on it would wait for ever.
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.NotInPlace;
            case ServerBakePlanner.Action.WaitForOwner:
                Resolve(zone, action, ServerBakePlanner.WriteReport.NotAttempted);
                return Outcome.Waiting;
            case ServerBakePlanner.Action.CreateCompiler:
            case ServerBakePlanner.Action.WriteSavedCompiler:
                ServerBakeBuilderRequests.Answer asked = AskTerrain(zone);
                // Capped: not asked at all, so no try is spent.
                if (asked == ServerBakeBuilderRequests.Answer.Capped)
                    return Outcome.TerrainNotReady;
                if (asked == ServerBakeBuilderRequests.Answer.Building)
                {
                    if (WaitsForTerrain(zone))
                        return Outcome.TerrainNotReady;
                    s_counts.Failed++;
                    Log.LogWarning($"[BAKE] zone {zone}: the game never built its terrain; not written");
                    Resolve(zone, action, ServerBakePlanner.WriteReport.Failed);
                    return Outcome.NotInPlace;
                }
                ZDO? existing = action == ServerBakePlanner.Action.WriteSavedCompiler ? saved[0] : null;
                WriteResult wrote = WriteOnTemporaryTerrain(zone, existing, out int bytes);
                switch (wrote)
                {
                    case WriteResult.Written:
                        if (existing == null)
                            s_counts.Created++;
                        else
                            s_counts.Rewritten++;
                        s_counts.Bytes += bytes;
                        if (walksOnly) s_counts.WalksOnly++;
                        s_ghostRepair.Succeeded(zone);
                        break;
                    case WriteResult.NothingToWrite:
                        s_counts.NothingToWrite++;
                        if (walksOnly) s_counts.WalksOnly++;
                        s_ghostRepair.Succeeded(zone);
                        break;
                    default:
                        // A write was attempted and failed: that, and only
                        // that, spends one of the zone's repair attempts.
                        s_counts.Failed++;
                        Resolve(zone, action, ServerBakePlanner.WriteReport.Failed);
                        return Outcome.NotInPlace;
                }
                return Outcome.Done;
            default:
                return Outcome.Done;
        }
    }

    /// <summary>
    /// Tell the repair ledger what became of this zone, and say whether there
    /// is any point coming back to it.
    ///
    /// EVERY path out of ProcessTerrain goes through here. A zone the ledger
    /// has handed over is marked as being in the queue and is not handed over
    /// again until the queue answers, so one that left without an answer would
    /// sit there for the rest of the session: never retried, never given up,
    /// and never counted. Waiting for a prerequisite is not an answer that
    /// costs anything; a write that was tried and failed is.
    /// </summary>
    private static bool Resolve(Vector2s zone, ServerBakePlanner.Action action,
        ServerBakePlanner.WriteReport report)
    {
        // The one mapping, the ledger's (GhostRepairLedger.Answer).
        switch (s_ghostRepair.Answer(zone, ServerBakePlanner.ResolveRepair(action, report), Time.time, RetryDelaySeconds))
        {
            case GhostRepairLedger.Answered.GaveUp:
                Log.LogWarning($"[BAKE] zone {zone}: {GhostRepairLedger.MaxFailedWrites} writes failed; given up. " +
                               "fixing the cause and restarting the game or server, or a new road network, will take it up afresh");
                return false;
            case GhostRepairLedger.Answered.EndedWatched:
                Log.LogWarning($"[BAKE] zone {zone}: its repair cannot be finished here and needs a person; no longer watched");
                return false;
            case GhostRepairLedger.Answered.Ended:
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// A zone generated before its road still has everything the game grew
    /// there. Remove, once per zone and network, what generation would have
    /// left out (VegetationClearing). Waits while another player is near the
    /// zone: a tree vanishing under someone's axe is not worth it. The rocks
    /// clipping the road go in the same pass (ClearSavedRocks).
    /// </summary>
    private static Outcome ProcessVegetation(Vector2s zone, bool generated, bool loadedHere, RoadRules rules, bool waitForPlayer = true, bool retirePending = true)
    {
        ServerBakePlanner.Clearing clearing = AssessClearing(zone, generated, loadedHere, out OwedClearing? owed, waitForPlayer);
        if (clearing == ServerBakePlanner.Clearing.WaitingForPlayer)
        {
            // Through the one scheduler, like every other deferral.
            s_ghostRepair.Defer(zone, Time.time, RetryDelaySeconds);
            return Outcome.Waiting;
        }
        if (clearing != ServerBakePlanner.Clearing.Owed || owed == null)
        {
            // Nothing owed here any more. Terrain's give-up, if it has one,
            // stands -- this says the PENDING work is done, not that terrain
            // is well again.
            if (retirePending) s_ghostRepair.PendingWorkDone(zone);
            return Outcome.Done;
        }
        VegetationClearing.ZoneAreas areas = owed.Areas;
        List<VegetationClearing.RoadCentre> road = owed.Road;
        bool rocks = owed.Rocks;
        // The rock pass could not run: the clearing is not done, so it is not recorded as done.
        bool rocksUndone = false;
        if (owed.Work)
        {
            // The rock pass makes the zone's terrain: asked for before anything is removed, so a zone whose terrain the
            // game is still building comes back through the queue whole, rather than waiting on the main thread.
            List<(ZDO zdo, GameObject prefab)> savedRocks = rocks ? FindSavedRocks(zone) : new List<(ZDO, GameObject)>();
            ServerBakeBuilderRequests.Answer rockTerrain = savedRocks.Count > 0 ? RockTerrainReady(zone) : ServerBakeBuilderRequests.Answer.Ready;
            // Capped: not asked at all, so no try is spent.
            if (rockTerrain == ServerBakeBuilderRequests.Answer.Capped)
                return Outcome.TerrainNotReady;
            if (rockTerrain == ServerBakeBuilderRequests.Answer.Building)
            {
                if (WaitsForTerrain(zone))
                    return Outcome.TerrainNotReady;
                Log.LogWarning($"[BAKE] zone {zone}: the game never built its terrain; its saved rocks are not cleared, " +
                               "and its clearing stays owed (until the game or server restarts)");
                savedRocks.Clear();
                rocksUndone = true;
            }
            var vegetationClock = Stopwatch.StartNew();
            int removed = areas.AnyRoadOrStructure || road.Count > 0 ? RemoveVegetation(zone, areas, road) : 0;
            s_step.Vegetation = vegetationClock.Elapsed.TotalMilliseconds;
            if (removed > 0)
            {
                s_counts.VegetationZones++;
                s_counts.VegetationRemoved += removed;
                DevBuild.Say($"[BAKE] zone {zone}: removed {removed} trees, rocks and bushes from the road");
            }
            // Its rocks are the next frame's where the vegetation filled this one (gone now, so it comes back to them alone).
            if (removed > 0 && savedRocks.Count > 0 && s_step.Vegetation >= ServerBakeLoadScreen.SliceBudgetMs(HoldsFirstSpawn, FrameBudgetMs))
                return Outcome.More;
            // The vegetation pass may have taken some of those rocks (their ZDOs gone): found again after it.
            if (removed > 0 && savedRocks.Count > 0)
                savedRocks = FindSavedRocks(zone);
            if (savedRocks.Count > 0)
            {
                if (!ClearSavedRocks(zone, savedRocks, out int cleared, out bool more, rules))
                {
                    // Ready a moment ago, evicted from the builder's ready list since: back through the queue (the
                    // vegetation just removed is not found again).
                    if (WaitsForTerrain(zone))
                        return Outcome.TerrainNotReady;
                    Log.LogWarning($"[BAKE] zone {zone}: the game never built its terrain; its saved rocks are not cleared, " +
                                   "and its clearing stays owed (until the game or server restarts)");
                    rocksUndone = true;
                }
                s_counts.SavedRocks += cleared;
                if (more)
                {
                    s_notReady.Remove(zone);
                    return Outcome.More;
                }
            }
        }
        if (!rocksUndone) VegetationClearing.MarkCleared(zone, owed.Gathered);
        // Vegetation is finished for this zone and this network. If terrain
        // gave up earlier it stays given up; what goes is the pending entry,
        // which otherwise kept the bake from ever reporting itself done.
        if (retirePending) s_ghostRepair.PendingWorkDone(zone);
        return Outcome.Done;
    }

    /// <summary>
    /// Clears vegetation &amp; saved/live rocks in a loaded zone touched by a freshly added road (<see cref="ManualRoadApplication"/>),
    /// routing through <see cref="ProcessVegetation"/> with only the wait-for-player gate skipped so the saved-rock pass,
    /// per-frame slice budget, and ghost-repair ledger deferral all apply consistently.
    /// </summary>
    internal static void ClearLoadedZone(Vector2s zone)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || ZoneSystem.instance == null || ZDOMan.instance == null || ZNetScene.instance == null)
            return;
        if (!ZoneSystem.instance.m_zones.ContainsKey(zone))
            return;
        bool generated = ZoneSystem.instance.IsZoneGenerated(zone);
        Outcome outcome = ProcessVegetation(zone, generated, loadedHere: true, RoadRules.OfNetwork, waitForPlayer: false);
        if (outcome is Outcome.More or Outcome.TerrainNotReady)
            s_ghostRepair.Defer(zone, Time.time, 0f);
        RoadRockClearing.LookAgain(new[] { zone });
    }

    /// <summary>What a zone owes its clearing, read once for the pass and the report alike: the version it was read at (the
    /// work's upper bound, VegetationClearing.MarkCleared), the appends it owes (VegetationClearing.OwedSince), their clear
    /// areas and road points, and whether its saved rocks are owed too.</summary>
    private sealed class OwedClearing
    {
        public int Gathered, Since;
        public VegetationClearing.ZoneAreas Areas;
        public List<VegetationClearing.RoadCentre> Road = new();
        public bool Rocks;
        public bool Work => Areas.AnyRoadOrStructure || Road.Count > 0 || Rocks;
    }

    private static OwedClearing GatherClearing(Vector2s zone, bool loadedHere)
    {
        var owed = new OwedClearing { Gathered = RoadSpatialGrid.RoadNetworkVersion, Since = VegetationClearing.OwedSince(zone) };
        owed.Areas = RoadClearAreaManager.ForBake(zone, owed.Since, out owed.Road);
        owed.Rocks = ServerBakePlanner.SavedRocksOwed(loadedHere);
        return owed;
    }

    /// <summary>The zone's clearing as the pass and a developer's road_bake read it (ServerBakePlanner.AssessClearing), with what it owes
    /// when it owes anything (<paramref name="owed"/>). Reads only: nothing is queued, deferred, recorded or removed.</summary>
    private static ServerBakePlanner.Clearing AssessClearing(Vector2s zone, bool generated, bool loadedHere, out OwedClearing? owed, bool waitForPlayer = true)
    {
        OwedClearing? gathered = null;
        ServerBakePlanner.Clearing clearing = ServerBakePlanner.AssessClearing(s_faults.IsQuarantined(zone), generated,
            VegetationClearing.IsCleared(zone, RoadSpatialGrid.RoadNetworkVersion), NetworkCutoff.Excludes(zone),
            () => (gathered = GatherClearing(zone, loadedHere)).Work, () => AnyPeerNear(zone), waitForPlayer);
        owed = gathered;
        return clearing;
    }

    /// <summary>A saved object's scale, as ZNetView restores it: the saved scale or scalar (PlacedLocationReader.SavedScale, the one
    /// reader of them), else the prefab's
    /// own.</summary>
    private static float SavedScale(ZDO zdo)
    {
        if (PlacedLocationReader.SavedScale(zdo) is Vector3 saved) return saved.x;
        GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
        return prefab != null ? prefab.transform.localScale.x : 1f;
    }

    private static Vector3 SavedScaleVector(ZDO zdo)
    {
        if (PlacedLocationReader.SavedScale(zdo) is Vector3 saved) return saved;
        GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
        return prefab != null ? prefab.transform.localScale : Vector3.one;
    }

    private static bool AnyPeerNear(Vector2s zone)
    {
        Vector3 centre = ZoneSystem.GetZonePos(zone);
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            if (ZNetScene.InActiveArea(centre, peer.GetRefPos()))
                return true;
        // ZNet's peer list leaves out the host's own player (listen host, single player).
        return Player.m_localPlayer != null && ZNetScene.InActiveArea(centre, Player.m_localPlayer.transform.position);
    }

    private static List<VegetationClearing.Footprint> LocationsNear(Vector2s zone)
    {
        var locations = new List<VegetationClearing.Footprint>();
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var home = new Vector2s(zone.x + dx, zone.y + dy);
                if (!ZoneSystem.instance.m_locationInstances.TryGetValue(home, out ZoneSystem.LocationInstance location) ||
                    location.m_location == null)
                    continue;
                var centre = new Vector2(location.m_position.x, location.m_position.z);
                string prefab = location.m_location.m_prefab.name;
                bool placed = location.m_placed;
                locations.Add(new VegetationClearing.Footprint(centre, location.m_location.m_exteriorRadius,
                    (at, objectPrefab) => PlacedLocationReader.PartOfPlaced(home, centre, prefab, placed, at, objectPrefab)));
            }
        }
        return locations;
    }

    /// <summary>
    /// Ground a player has built on, as a circle around each of their objects,
    /// gathered from this zone AND its eight neighbours. Vegetation standing
    /// there is left alone, planted or not: see VegetationClearing.ShouldRemove
    /// for what the save cannot tell us.
    ///
    /// The neighbours are the whole point. A hut at (31, 0) and a tree at
    /// (33, 0) are two metres apart with a zone border between them; the border
    /// is an artefact of how the world is stored, not a fact about the ground,
    /// and a protection radius that stopped at it would be 8 m in the middle of
    /// a zone and nothing at its edge. The radius is smaller than a zone
    /// (asserted in the tests), so the eight neighbours reach everything that
    /// can reach in.
    /// </summary>
    private static List<VegetationClearing.Footprint> PlayerGroundNear(Vector2s zone)
    {
        var ground = new List<VegetationClearing.Footprint>();
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var zdos = new List<ZDO>();
                // A fresh visited set per call, as every other caller does:
                // sharing one would make the later zones return nothing.
                ZDOMan.instance.FindObjects(new Vector2s(zone.x + dx, zone.y + dy), zdos,
                    new HashSet<ZoneSystem.SectorIndex>());
                foreach (ZDO zdo in zdos)
                {
                    if (!PlayerChanges.IsPlayers(zdo))
                        continue;
                    Vector3 position = zdo.GetPosition();
                    ground.Add(new VegetationClearing.Footprint(
                        new Vector2(position.x, position.z), VegetationClearing.PlayerGroundRadius));
                }
            }
        }
        return ground;
    }

    /// <summary>A saved object's tilt and the height of its origin, as the game laid it (VegetationClearing.Lean).</summary>
    private static VegetationClearing.Lean LeanOf(ZDO zdo)
    {
        Vector3 euler = zdo.GetRotation().eulerAngles;
        return new VegetationClearing.Lean(euler.x, euler.z, zdo.GetPosition().y);
    }

    /// <summary>Every saved object of the zone judged as the pass judges it (VegetationClearing.Decide, with the zone's
    /// locations and player ground): <paramref name="verdict"/> gets each object, its verdict, the yaw it would be turned to
    /// and its rotation as Euler angles. The pass and a developer's road_bake count share it, so they cannot disagree.</summary>
    private static void JudgeVegetation(Vector2s zone, VegetationClearing.ZoneAreas areas, List<VegetationClearing.RoadCentre> road,
        Action<ZDO, VegetationClearing.Lying, float, Vector3> verdict)
    {
        HashSet<int> vegetation = VegetationPrefabs();
        List<VegetationClearing.Footprint> locations = LocationsNear(zone);
        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
        List<VegetationClearing.Footprint> playerGround = PlayerGroundNear(zone);
        foreach (ZDO zdo in zdos)
        {
            Vector3 position = zdo.GetPosition();
            Vector3 euler = zdo.GetRotation().eulerAngles;
            float scale = SavedScale(zdo);
            // How high it stands, as generation reads it: its prefab's solid colliders at its scale over its origin (only
            // vegetation is judged).
            GameObject? prefab = vegetation.Contains(zdo.GetPrefab()) ? ZNetScene.instance.GetPrefab(zdo.GetPrefab()) : null;
            VegetationClearing.Body? body = prefab != null ? VegetationClearing.Body.Of(PlacedLocationReader.LocalBox(prefab), position.y, scale) : null;
            VegetationClearing.Lying lying = VegetationClearing.Decide(zdo.GetPrefab(), new Vector2(position.x, position.z),
                PlayerChanges.IsPlayers(zdo), vegetation, areas, locations, playerGround, road, scale,
                euler.y, out float turned, LeanOf(zdo), body);
            verdict(zdo, lying, turned, euler);
        }
    }

    private static int RemoveVegetation(Vector2s zone, VegetationClearing.ZoneAreas areas,
        List<VegetationClearing.RoadCentre> road)
    {
        long me = ZDOMan.GetSessionID();
        int removed = 0;
        JudgeVegetation(zone, areas, road, (zdo, verdict, turned, euler) =>
        {
            Vector3 position = zdo.GetPosition();
            VegetationClearing.Note(zdo.GetPrefab(), new Vector2(position.x, position.z), verdict, euler.y, turned);
            ZNetView instance = ZNetScene.instance.FindInstance(zdo);
            if (verdict == VegetationClearing.Lying.Turned || verdict == VegetationClearing.Lying.Through)
            {
                // A log lying across the road, turned beside it, or armour turned so the road runs through it, with its lean
                // kept (VegetationClearing.Lie).
                Quaternion previousRotation = zdo.GetRotation();
                Quaternion rotation = Quaternion.Euler(euler.x, turned, euler.z);
                if (RoadNetworkCommitLog.HasActiveCommits)
                    RoadNetworkCommitLog.RecordClearedVegetation(
                        zdo.GetPrefab(), position, rotation, SavedScaleVector(zdo),
                        wasTurnedLog: true, previousRotation: previousRotation, originalZdoId: zdo.m_uid);
                if (instance != null) { instance.ClaimOwnership(); instance.transform.rotation = rotation; }
                else zdo.SetOwner(me);
                zdo.SetRotation(rotation);
                s_counts.VegetationTurned++;
                return;
            }
            if (verdict != VegetationClearing.Lying.Remove)
                return;
            if (RoadNetworkCommitLog.HasActiveCommits)
                RoadNetworkCommitLog.RecordClearedVegetation(
                    zdo.GetPrefab(), position, zdo.GetRotation(), SavedScaleVector(zdo),
                    wasTurnedLog: false, previousRotation: zdo.GetRotation(), originalZdoId: zdo.m_uid);
            // As StructurePlacement.ClearSpawnedPieces: through the scene when the
            // object is alive here, straight from the ZDOs otherwise.
            if (instance != null)
            {
                instance.ClaimOwnership();
                // Destroy is deferred: nothing later in this zone's pass (the rock carve's support
                // test) may lean on an object that is about to vanish.
                foreach (var c in instance.GetComponentsInChildren<Collider>()) c.enabled = false;
                ZNetScene.instance.Destroy(instance.gameObject);
            }
            else
            {
                zdo.SetOwner(me);
                ZDOMan.instance.DestroyZDO(zdo);
            }
            removed++;
        });
        return removed;
    }

    internal static HashSet<int> VegetationPrefabs()
    {
        if (s_vegetationPrefabs != null)
            return s_vegetationPrefabs;
        s_vegetationPrefabs = new HashSet<int>();
        foreach (ZoneSystem.ZoneVegetation vegetation in ZoneSystem.instance.m_vegetation)
        {
            if (vegetation.m_prefab != null)
                s_vegetationPrefabs.Add(vegetation.m_prefab.name.GetStableHashCode());
        }
        DevBuild.Say($"[BAKE] {s_vegetationPrefabs.Count} vegetation prefabs");
        return s_vegetationPrefabs;
    }


    private static List<ServerBakePlanner.Compiler> Describe(List<ZDO> compilers, Vector2s zone)
    {
        var facts = new List<ServerBakePlanner.Compiler>(compilers.Count);
        long me = ZDOMan.GetSessionID();
        foreach (ZDO zdo in compilers)
        {
            long owner = zdo.GetOwner();
            bool ownerActiveHere = owner != 0 && owner != me &&
                                   ZDOMan.instance.IsInPeerActiveArea(zdo.GetPosition(), owner);
            int applied = zdo.GetInt(RoadTerrainModifier.AppliedVersionHash);
            facts.Add(new ServerBakePlanner.Compiler(applied, owner, ownerActiveHere,
                RoadTerrainModifier.CarriesCurrentRoads(zone, applied)));
        }
        return facts;
    }

    /// <summary>Ask the game for a zone's terrain within the bake's share of the builder (ServerBakeBuilderRequests):
    /// the zone holds a request slot from now until ProcessZone is finished with it.</summary>
    private static ServerBakeBuilderRequests.Answer AskTerrain(Vector2s zone) => s_requests.Ask(zone, () => TerrainReady(zone));

    /// <summary>Whether the game has the zone's terrain built (asking starts the build), as SpawnZone checks.</summary>
    private static bool TerrainReady(Vector2s zone)
    {
        Heightmap? template = ZoneTemplate();
        if (template == null || HeightmapBuilder.instance == null || WorldGenerator.instance == null)
            return false;
        return HeightmapBuilder.instance.IsTerrainReady(ZoneSystem.GetZonePos(zone), template.m_width,
            template.m_scale, template.IsDistantLod, WorldGenerator.instance);
    }

    /// <summary>The zone prefab's heightmap: the width, scale and detail every zone's terrain is built with.</summary>
    private static Heightmap? ZoneTemplate() => ZoneSystem.instance.m_zonePrefab.GetComponentInChildren<Heightmap>();

    /// <summary>
    /// Write a zone the server does not have loaded: make the zone's terrain
    /// the way the game makes a zone, bring its compiler to life against it
    /// (the saved one, or a new one if it has none), and take both down again,
    /// leaving only the compiler's ZDO: stamped, and empty where the roads change nothing in the zone (kept, as the live
    /// zone's writer keeps one, so no later load writes the zone again: RoadTerrainModifier.AppliedVersionHash).
    /// </summary>
    private static WriteResult WriteOnTemporaryTerrain(Vector2s zone, ZDO? saved, out int bytes)
    {
        bytes = 0;
        var clock = Stopwatch.StartNew();
        GameObject? root = null;
        GameObject? compiler = null;
        WriteResult result = WriteResult.Failed;
        try
        {
            root = Object.Instantiate(ZoneSystem.instance.m_zonePrefab, ZoneSystem.GetZonePos(zone), Quaternion.identity);
            Heightmap? hmap = root.GetComponentInChildren<Heightmap>();
            if (hmap == null || !EnsureGenerated(hmap))
            {
                Log.LogWarning($"[BAKE] zone {zone}: no terrain to write against; not written");
                return result;
            }
            KeepBuildData(zone, hmap);
            RoadTerrainModifier.LastWriteOutcome = RoadTerrainModifier.WriteOutcome.None;
            compiler = saved != null ? BringSavedCompilerAlive(saved, hmap) : CreateCompiler(hmap);
            result = Written(zone, compiler, hmap, out bytes);
            DevBuild.Say($"[BAKE] zone {zone}: {(saved != null ? "saved" : "new")} compiler {result}, " +
                         $"{bytes} bytes, {clock.Elapsed.TotalMilliseconds:F1} ms");
            return result;
        }
        finally
        {
            if (compiler != null)
                Release(compiler, bound: saved != null);
            if (root != null)
                Object.DestroyImmediate(root);
        }
    }

    /// <summary>The ghost-generation path: the zone's own heightmap, still alive.</summary>
    private static WriteResult WriteOnGhostTerrain(Vector2s zone, Heightmap hmap, out bool created, out int bytes)
    {
        created = false;
        bytes = 0;

        TerrainComp? live = TerrainComp.FindTerrainCompiler(hmap.transform.position);
        if (live != null)
        {
            // Made while the zone was being populated (a location's own
            // terrain operation): its Awake postfix already offered it the
            // roads. It is the game's object, not ours to take down; whether
            // the write went in (or there was nothing to write) is Written's.
            return Written(zone, live.gameObject, hmap, out bytes);
        }

        List<ZDO> saved = RoadTerrainModifier.SavedTerrainCompilers(zone);
        ServerBakePlanner.Action action = ServerBakePlanner.Decide(RoadSpatialGrid.RoadNetworkVersion,
            generated: true, generatedBeforeNetwork: NetworkCutoff.Excludes(zone), loadedHere: false, Describe(saved, zone), ZDOMan.GetSessionID());
        GameObject? go = null;
        bool bound = false;
        WriteResult result = WriteResult.Failed;
        RoadTerrainModifier.LastWriteOutcome = RoadTerrainModifier.WriteOutcome.None;
        try
        {
            switch (action)
            {
                case ServerBakePlanner.Action.AlreadyCurrent:
                    return result = WriteResult.Written;
                case ServerBakePlanner.Action.CreateCompiler:
                    go = CreateCompiler(hmap);
                    created = true;
                    break;
                case ServerBakePlanner.Action.WriteSavedCompiler:
                    go = BringSavedCompilerAlive(saved[0], hmap);
                    bound = true;
                    break;
                case ServerBakePlanner.Action.GeneratedBeforeNetwork:
                    // Left as it is (NetworkCutoff): nothing owed, so no failure and no repair entry.
                    return result = WriteResult.NothingToWrite;
                default:
                    Log.LogWarning($"[BAKE] zone {zone} (generated for a peer): {action}; not written now");
                    return result;
            }
            result = Written(zone, go, hmap, out bytes);
            return result;
        }
        finally
        {
            if (go != null)
                Release(go, bound);
        }
    }

    private static bool EnsureGenerated(Heightmap hmap)
    {
        if (hmap.GetPaintMask() == null)
            hmap.Regenerate();
        return hmap.GetPaintMask() != null;
    }

    /// <summary>
    /// Whether the compiler came alive against this heightmap and now carries
    /// the current roads. Its Awake postfix (RoadTerrainModifier.
    /// OnTerrainCompilerReady) queued the write; complete the rebuild before
    /// checking its stamp and releasing the temporary terrain.
    /// </summary>
    private static WriteResult Written(Vector2s zone, GameObject? go, Heightmap hmap, out int bytes)
    {
        bytes = 0;
        TerrainComp? tc = go != null ? go.GetComponent<TerrainComp>() : null;
        if (tc == null || tc.m_nview == null || !tc.m_nview.IsValid())
        {
            Log.LogWarning($"[BAKE] zone {zone}: the terrain compiler did not come alive; not written");
            return WriteResult.Failed;
        }
        if (tc.m_hmap != hmap)
        {
            Log.LogWarning($"[BAKE] zone {zone}: the terrain compiler found another heightmap; not written");
            return WriteResult.Failed;
        }
        RoadTerrainModifier.CompletePendingTerrain(tc, hmap);
        switch (ServerBakePlanner.ReportOf(RoadTerrainModifier.CarriesCurrentRoads(tc), RoadTerrainModifier.LastWriteOutcome))
        {
            // Points just outside the zone that reach into it too faintly to
            // change anything: nothing is wrong, there is simply nothing to do.
            // The compiler is stamped all the same and kept, empty.
            case ServerBakePlanner.WriteReport.NothingToWrite:
                return WriteResult.NothingToWrite;
            case ServerBakePlanner.WriteReport.Failed:
                Log.LogWarning($"[BAKE] zone {zone}: the roads did not go into its terrain compiler");
                return WriteResult.Failed;
        }
        bytes = tc.m_nview.GetZDO().GetByteArray(ZDOVars.s_TCData)?.Length ?? 0;
        return WriteResult.Written;
    }

    /// <summary>
    /// Ghost init, as the game creates the objects of a zone it generates for
    /// a remote peer: the ZDO is made, the object is not registered with the
    /// scene, and destroying the object leaves the ZDO in the world.
    /// </summary>
    private static GameObject CreateCompiler(Heightmap hmap)
    {
        ZNetView.StartGhostInit();
        try
        {
            return Object.Instantiate(hmap.m_terrainCompilerPrefab, hmap.transform.position, Quaternion.identity);
        }
        finally
        {
            ZNetView.FinishGhostInit();
        }
    }

    /// <summary>
    /// Bring a saved compiler to life exactly as ZNetScene does, so its Awake
    /// loads the terrain edits already in it and the roads are written on top.
    /// Its owner, if any, is gone or elsewhere (the planner waits otherwise);
    /// the game hands it back to the next peer that comes near, as it does
    /// with every object the server generates.
    /// </summary>
    private static GameObject? BringSavedCompilerAlive(ZDO zdo, Heightmap hmap) => BringSavedAlive(zdo, hmap.m_terrainCompilerPrefab);

    private static GameObject? BringSavedAlive(ZDO zdo, GameObject prefab, bool takeOwner = true)
    {
        if (takeOwner && !zdo.IsOwner())
            zdo.SetOwner(ZDOMan.GetSessionID());
        ZNetView.m_useInitZDO = true;
        ZNetView.m_initZDO = zdo;
        try
        {
            return Object.Instantiate(prefab, zdo.GetPosition(), zdo.GetRotation());
        }
        finally
        {
            if (ZNetView.m_initZDO != null)
            {
                Log.LogWarning($"[BAKE] saved {prefab.name} {zdo.m_uid} was not taken up by the object made for it");
                ZNetView.m_initZDO = null;
            }
            ZNetView.m_useInitZDO = false;
        }
    }

    /// <summary>
    /// Take a compiler down and keep its ZDO. A saved one is first undone from
    /// the scene the way ZNetScene removes an object that leaves its area.
    /// </summary>
    private static void Release(GameObject go, bool bound, bool releaseCompiler = true)
    {
        ZNetView? view = go.GetComponent<ZNetView>();
        ZDO? zdo = view != null ? view.GetZDO() : null;
        if (bound && view != null && zdo != null)
        {
            ZNetScene.instance.m_instances.Remove(zdo);
            view.ResetZDO();
        }
        Object.DestroyImmediate(go);
        // On a headless dedicated server, temporary terrain writes leave no live TerrainComp behind:
        // release compiler ownership back to unowned (0) and push the ZDO so clients in active area
        // receive the write immediately and are never locked out of reverting or editing their zone.
        if (releaseCompiler && zdo != null && ZNet.instance != null && ZNet.instance.IsDedicated()
            && zdo.GetPrefab() == RoadTerrainModifier.TerrainCompilerPrefabHash)
        {
            if (zdo.IsOwner())
                zdo.SetOwner(0L);
            ZDOMan.instance?.ForceSendZDO(zdo.m_uid);
        }
    }
}
