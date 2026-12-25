using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Staged generation: a world's first load builds the starter island and any chosen island near
/// it (<see cref="RoadRules.StagedFirstLoadRadius"/>) before play and leaves the rest to be built afterwards. The one owner of which first network is staged
/// (<see cref="Stages"/>) and of which chosen islands wait (<see cref="Later"/>). The world's selection, each island's
/// destinations, its number in the chosen order (its tag, <see cref="CrossIslandReads"/>) and its share of the pitch budget
/// are the whole list's whatever waits (RoadNetworkGenerator.GenerationWork.Plan), so an island built later is built as it
/// would have been with every island built first.
/// </summary>
internal static class StagedIslands
{
    /// <summary>Whether a world's new first network is staged (the one lifecycle policy for a first load):
    /// always where the host plays through the game's screen (<paramref name="hosted"/>: single player, or a player hosting; it
    /// is offered Play now, RoadLifecycleManager.PlayNow), and on a dedicated server only with the run's record saying so
    /// (<see cref="RoadRules.StagedGeneration"/>, Off by default: letting players in before every island is built is the
    /// server's choice); never through land explored before (<see cref="NetworkCutoff.Next.IncludeKeeping"/>, the first load's
    /// IncludeExplored answer), which builds every island first. Asked only by the first load
    /// (RoadLifecycleManager.GenerationRequest.FirstLoad); an operator's run never stages. A saved queue asks nothing of it: it
    /// always resumes (<see cref="Resume"/>).</summary>
    internal static bool Stages(RoadRules rules, NetworkCutoff.Next cutoff, bool hosted) =>
        (hosted || rules.StagedGeneration) && cutoff.IncludeKeeping == null;

    /// <summary>Of <paramref name="chosen"/> (the islands a generation builds, in the chosen order), the places in that order of
    /// those left for later: every island but the one holding <paramref name="spawn"/> (the starter island, always built first)
    /// and those whose land lies within <paramref name="radius"/> metres of its land (<see cref="Island.LiesWithin"/>). With no
    /// chosen island holding the spawn (it is at sea, or on an island that gets no roads), those with a land cell's centre
    /// that near the spawn itself.</summary>
    internal static HashSet<int> Later(IReadOnlyList<Island> chosen, Vector3 spawn, float radius)
    {
        var later = new HashSet<int>();
        var at = new Vector2(spawn.x, spawn.z);
        float reach = radius * radius;
        Island? starter = chosen.FirstOrDefault(i => i.ContainsPoint(spawn));
        for (int i = 0; i < chosen.Count; i++)
        {
            Island island = chosen[i];
            if (ReferenceEquals(island, starter)) continue;
            bool near = false;
            if (starter != null) near = radius > 0f && island.LiesWithin(radius, starter);
            else
                foreach (Vector2Int cell in island.Cells)
                    if ((island.CellToWorld(cell) - at).sqrMagnitude <= reach) { near = true; break; }
            if (!near) later.Add(i);
        }
        return later;
    }

    /// <summary>The run whose prepared session (its workers' world, record, searches and locations not placed,
    /// RoadNetworkGenerator.ReleaseWorkerSnapshot) a staged queue holds past the run's first network, for the islands it left
    /// for later; null when none does. Main thread only.</summary>
    private static RoadNetworkGenerator.GenerationWork? s_held;

    /// <summary>Whether a staged queue holds a run's prepared session, or is preparing one again on a loaded network
    /// (<see cref="Resume"/>): the run's end then opens the game's lookups (the seal) but keeps what its workers read
    /// (RoadNetworkGenerator.ReleaseGenerationResources, CompleteGeneration), and manual roads and operators' runs are refused.</summary>
    internal static bool Holds => s_held != null || s_resume != null;

    /// <summary>The run <paramref name="work"/>'s prepared session handed to the staged queue that builds the islands it left
    /// for later (<see cref="RoadNetworkGenerator.GenerationWork.Later"/>), before the run ends: the one transfer of it, on the
    /// main thread, with the zones players explored while islands waited (<paramref name="explored"/>: none for a first load, a
    /// resumed queue's saved ones and those generated while it was prepared again). A run that leaves nothing for later has
    /// nothing to hand over, and one queue holds one session.</summary>
    internal static void Take(RoadNetworkGenerator.GenerationWork work, IEnumerable<Vector2s>? explored = null)
    {
        if (work.Later.Count == 0) throw new System.InvalidOperationException("the run leaves no island for later: its session ends with it");
        if (s_held != null) throw new System.InvalidOperationException("a staged queue already holds a run's session");
        s_held = work;
        s_chosen = work.Islands.Select(i => i.Island).ToList();
        s_activity = new RoadIslandActivity(work.Later.Count, work.Later.Count, slotBase: work.Islands.Count, background: true);
        s_starting = StartingArea.None;
        s_kept = null;
        s_unread = false;
        s_stopped = false;
        s_unforgotten.Clear();
        s_wentBack.Clear();
        s_zones = ZoneSystem.instance;
        s_explored = new HashSet<Vector2s>(explored ?? System.Array.Empty<Vector2s>());
        s_reach = new Dictionary<int, HashSet<Vector2s>>();
        s_heldForPlayers = new HashSet<int>();
        s_sessionClock.Reset();
        s_sessionBuiltCount = 0;
        s_sessionBuiltSecondsSum = 0;
        // Its islands' checkpoints written from now on, where the run has a store (CheckpointStore.ForRun): a first
        // load's, continuing from no save; a saved queue's store is open already (Resume).
        if (CheckpointWriter.Store == null && CheckpointStore.ForRun(work.Rules) is CheckpointStore store) CheckpointWriter.Open(store, loaded: null);
    }

    /// <summary>Where the starting area of the run whose session the queue holds stands (<see cref="TakeStarting"/>): none pending
    /// (a run that handed over at its end, a resumed queue, or its starting area published), its islands being built, or built
    /// and not yet published. Main thread.</summary>
    private enum StartingArea { None, Building, Built }

    private static StartingArea s_starting;

    /// <summary>
    /// A staged first load's prepared session handed to the queue as its run's islands (the starting area) start to be built
    /// (RoadLifecycleManager, before the run's workers start), on the main thread: all the work starts right away, the
    /// islands left for later filling the workers the starting area leaves free (<see cref="Tick"/>, <see cref="MayStartAnother"/>:
    /// only once every island of the run is let start, below normal priority, in the background budget, RoadParallel). Play now
    /// still waits for the starting area alone. Until it is published (<see cref="StartersPublished"/>) no island left for later
    /// is published or counted off the queue (one whose work ends first waits, hidden, and is published by the queue's next
    /// frames after it), no forgetting replaces the stores the run's workers write until they have ended
    /// (<see cref="StartersBuilt"/>), and a save writes no record (the network is not published yet).
    /// </summary>
    internal static void TakeStarting(RoadNetworkGenerator.GenerationWork work)
    {
        Take(work);
        s_starting = StartingArea.Building;
    }

    /// <summary>The run's workers have ended (RoadLifecycleManager, joined, before its network completes): a forgetting may
    /// replace the stores now (<see cref="Forget"/>). Main thread.</summary>
    internal static void StartersBuilt()
    {
        if (s_starting == StartingArea.Building) s_starting = StartingArea.Built;
        ForgetWaiting();
    }

    /// <summary>The run's network (the starting area) is published (RoadLifecycleManager, after CompleteGeneration): the islands
    /// left for later are published as their work ends from now on (<see cref="Tick"/>), and those that failed beside it and were let
    /// go of (<see cref="Failed"/>) leave the queue. Main thread.</summary>
    internal static void StartersPublished()
    {
        s_starting = StartingArea.None;
        if (s_held is not RoadNetworkGenerator.GenerationWork work) return;
        foreach (var (tag, _, _) in work.FailedIslands)
            if (work.Later.Contains(tag - 1) && BuildingIsland(tag) == null) LeavesQueue(work, tag - 1);
    }

    /// <summary>Whether the queue holds a run whose starting area is not published yet (<see cref="TakeStarting"/>): nobody is
    /// in the world, so the queue starts islands as before any player is in (nearest the world's centre first). Main thread.</summary>
    internal static bool StartingAreaPending => s_starting != StartingArea.None;

    /// <summary>A saved staged queue's run being prepared again (RoadNetworkGenerator.BeginStagedResume), stepped by
    /// <see cref="Tick"/> under the frame budget, or null. Main thread.</summary>
    private static RoadPreparation? s_resume;

    /// <summary>How many islands the saved queue being prepared again (<see cref="s_resume"/>) left waiting.</summary>
    private static int s_resumeLeft;

    /// <summary>
    /// The network a save loaded, on the server (RoadLifecycleManager's load): with a staged queue's saved record
    /// (StagedQueueRecord), the queue resumes whatever Roads.StagedGeneration says, hosted or dedicated (the setting
    /// decides only whether a new first load on a dedicated server stages; no world is left half-built): its run prepared again
    /// from the record (RoadNetworkGenerator.BeginStagedResume, <see cref="Tick"/> steps it), then built on as a first load's
    /// queue is, with the saved run's settings, straight into play (its first network is published). A record that cannot be
    /// read, or whose settings are not this version's, is said and kept as saved; one saved for another network (a network made
    /// since) is said and cleared at the next save. Nothing where there is no record.
    /// </summary>
    internal static void Resume()
    {
        byte[]? bytes = RoadNetworkPersistence.LoadStagedQueue();
        if (s_held != null || s_resume != null) return;
        var log = ProceduralRoadsPlugin.ProceduralRoadsLogger;
        if (bytes == null || bytes.Length == 0)
        {
            // No island waits: no checkpoint of the world's is built on (islands published since a save, a queue that finished).
            DeleteCheckpoints();
            return;
        }
        StagedQueueRecord? record;
        try { record = StagedQueueRecord.Read(bytes); }
        catch (System.Exception e) when (e is not System.OutOfMemoryException)
        {
            log.LogWarning($"Staged generation not resumed: the saved queue cannot be read ({e.Message}); it is kept as it is");
            s_unread = true;
            return;
        }
        if (record == null) return;
        if (record.NetworkVersion != RoadSpatialGrid.RoadNetworkVersion)
        {
            log.LogWarning($"Staged generation not resumed: the saved queue was saved for road network {record.NetworkVersion}, not this one ({RoadSpatialGrid.RoadNetworkVersion}); it is cleared at the next save");
            s_finished = true;
            DeleteCheckpoints();
            return;
        }
        s_kept = record;
        s_explored = new HashSet<Vector2s>(record.Explored);
        // A record of the network this build could not read is written back as saved on every save (RoadNetworkPersistence's
        // kept records): an island built on it would be missing from that record (its staircases, its starts, ...).
        string unread = string.Join(", ", RoadNetworkPersistence.KeptRecords);
        if (unread.Length > 0)
        {
            log.LogWarning($"Staged generation not resumed: the saved network's {unread} could not be read, and an island built now would not be saved with them; the saved queue is kept as it is");
            return;
        }
        s_resumeLeft = record.Islands.Count;
        s_stopped = false;
        // Its islands built on from the checkpoints the loaded save continues from (CheckpointWriter.Open).
        if (CheckpointStore.ForRun(record.Rules) is CheckpointStore store) CheckpointWriter.Open(store, RoadNetworkPersistence.LoadSaveId());
        s_resume = RoadNetworkGenerator.BeginStagedResume(record);
    }

    /// <summary>The loaded world's checkpoints deleted (CheckpointStore.DeleteOfLoadedWorld): its load leaves no island to build on
    /// (<see cref="Resume"/>), or a queue finished this session has its record cleared (<see cref="BeforeSave"/>). A disk that refuses is said; they are deleted at a later load.</summary>
    private static void DeleteCheckpoints()
    {
        try { CheckpointStore.DeleteOfLoadedWorld(); }
        catch (System.Exception e) when (e is System.IO.IOException or System.UnauthorizedAccessException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Staged generation: the world's old island checkpoints could not be deleted ({e.Message})");
        }
    }

    /// <summary>The saved queue this session keeps as it was saved (its run being prepared again, or that
    /// preparation refused, or the network this build could not wholly read beside it), or null: its islands still wait, so the zones players explore meanwhile are recorded
    /// (<see cref="BeforeZoneRead"/>) and each save writes it again with them (<see cref="BeforeSave"/>), or the land players saw
    /// would be saved as the network's (NetworkCutoff.Record) and lose its protection. Main thread.</summary>
    private static StagedQueueRecord? s_kept;

    /// <summary>A saved queue this build could not read (its format or settings not this version's, <see cref="Resume"/>), kept
    /// as saved for a build that can: it cannot be written again with the zones players explore meanwhile, so those zones are
    /// recorded all the same (<see cref="BeforeZoneRead"/>) and kept out of the network's at each save
    /// (<see cref="KeepExploredApart"/>), or a build that reads the record would plan its islands through land players saw.</summary>
    private static bool s_unread;

    /// <summary>The zones explored this session that the network owes nothing (ServerBakePlanner.NetworkZones) left alone by every
    /// writer from now on and saved as explored (NetworkCutoff.ExcludeStaged): the save beside an unread queue
    /// (<see cref="s_unread"/>). A zone the network writes stays its. Main thread.</summary>
    private static void KeepExploredApart()
    {
        if (s_explored.Count == 0) return;
        var apart = new HashSet<Vector2s>(s_explored);
        apart.ExceptWith(ServerBakePlanner.NetworkZones(out _));
        NetworkCutoff.ExcludeStaged(apart);
    }

    /// <summary>One frame's slice of the saved queue's preparation (<see cref="s_resume"/>): once done, its run taken
    /// (<see cref="Take"/>) and the game's lookups opened (RoadNetworkGenerator.ReleaseGenerationResources); refused or failed,
    /// said, the record kept as saved.</summary>
    private static void Prepare()
    {
        RoadPreparation preparation = s_resume!;
        bool done;
        try { done = preparation.Advance(); }
        catch (System.Exception e) when (e is not System.OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Staged generation not resumed: its preparation failed; the saved queue is kept as it is: {e}");
            done = true;
        }
        if (!done) return;
        s_resume = null;
        RoadNetworkGenerator.GenerationWork? work = preparation.Refusal == null ? preparation.TakeResult() : null;
        preparation.Dispose();
        if (work != null && work.Later.Count > 0) Take(work, s_explored);
        else if (work != null) { s_finished = true; s_kept = null; }
        RoadNetworkGenerator.ReleaseGenerationResources();
        if (!Holds) RoadNetworkGenerator.ApplyPendingRegistrations();
    }

    /// <summary>The zone system the held run's world was loaded into (<see cref="Take"/>): another one means the world went.</summary>
    private static ZoneSystem? s_zones;

    /// <summary>
    /// The zones players generated while the queue held its session (<see cref="BeforeZoneRead"/>: a zone not generated before
    /// its spawn, host, peer or ghost alike), main thread only. Not the zones the first load generated placing its locations:
    /// it records from <see cref="Take"/> on, under the first load's world hold. Every island plans round them, one being built
    /// from then on (NetworkCutoff.PlanStaged), and those in an island's <see cref="Reach"/> are left alone once it leaves the queue
    /// (NetworkCutoff.ExcludeStaged, <see cref="Finish"/>). Roads never go through land players saw without them.
    /// </summary>
    private static HashSet<Vector2s> s_explored = new();

    /// <summary>The zones an island's roads and structures may write: its land's zones and the ring of zones round them (a road
    /// point's writer reach, RoadSpatialGrid.ZoneReach, and its structures' bodies stay within one zone of its land). The zones that
    /// matter to its build as they are explored, and those explored on it that are left alone once it is built.</summary>
    internal static HashSet<Vector2s> Reach(Island island)
    {
        var reach = new HashSet<Vector2s>();
        foreach (Vector2s zone in island.Zones())
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    reach.Add(new Vector2s(zone.x + dx, zone.y + dy));
        return reach;
    }

    /// <summary>The held run's island in place <paramref name="place"/>'s <see cref="Reach"/>, worked out once per session.</summary>
    private static HashSet<Vector2s> ReachOf(RoadNetworkGenerator.GenerationWork work, int place)
    {
        if (!s_reach.TryGetValue(place, out HashSet<Vector2s>? reach)) s_reach[place] = reach = Reach(work.Islands[place].Island);
        return reach;
    }

    private static Dictionary<int, HashSet<Vector2s>> s_reach = new();

    /// <summary>The held run's chosen islands in their order (<see cref="Take"/>), for <see cref="Next"/> and the manual-road refusals without a new list.</summary>
    private static IReadOnlyList<Island> s_chosen = System.Array.Empty<Island>();

    /// <summary>
    /// The zones the game generates next with <paramref name="players"/> where they are: those not generated yet that
    /// ZoneSystem.CreateGhostZones makes round the host's own player and each peer, by the server's own simulation distance (near
    /// plus far, a square of zones when classic, else a circle) whatever a peer's setting. An island whose
    /// <see cref="Reach"/> holds one of them does not start, so it is planned round them from the start. It waits as long as the
    /// game takes to generate them, not until the players leave: a
    /// player on ground generated already holds nothing. A player who then moves on brings new zones into that distance: its
    /// build goes on round them, and goes back only for one a road of it runs through already (<see cref="BeforeZoneRead"/>).
    /// A zone generated already is the network's or explored (planned
    /// round): the island writes into it only at its publish, as any append does.
    /// </summary>
    internal static HashSet<Vector2s> AboutToGenerate(IReadOnlyList<(float x, float z)> players, ZoneSystem game)
    {
        var zones = new HashSet<Vector2s>();
        SimulationDistance distance = game.m_simulationDistance;
        int total = distance.TotalSimulationDistance;
        foreach (var (x, z) in players)
        {
            Vector2s at = ZoneSystem.GetZone(new Vector3(x, 0f, z));
            for (int dx = -total; dx <= total; dx++)
                for (int dy = -total; dy <= total; dy++)
                {
                    var zone = new Vector2s(at.x + dx, at.y + dy);
                    if ((distance.IsClassic || game.ZonesWithinRadius(at, zone, total, ghostZone: true)) && !game.IsZoneGenerated(zone))
                        zones.Add(zone);
                }
        }
        return zones;
    }

    /// <summary>The places of the islands said to wait for players to leave (said once per wait). Main thread.</summary>
    private static HashSet<int> s_heldForPlayers = new();

    /// <summary>The places of the islands that went back to a checkpoint (<see cref="GoesBack"/>) and have not started again, each
    /// with the time since, or since the last zone of its reach was explored after. Main thread.</summary>
    private static readonly Dictionary<int, System.Diagnostics.Stopwatch> s_wentBack = new();

    /// <summary>How long (seconds) no zone of an island's reach may have been explored before it starts again once it went back,
    /// with players in the world: one walking on along its roads sends it back once, not at every step.</summary>
    internal static float SettlesAfter { get; set; } = 30f;

    /// <summary>The held session let go of, once: its queue is empty, or the network it builds on ends (an unload, a new run, a
    /// fault, RoadNetworkGenerator.ResetData). Nothing where none is held.</summary>
    internal static void Release()
    {
        if (s_held == null) return;
        s_lastTotalIslands = s_held.Islands.Count;
        s_lastFailedIslands = s_held.FailedIslands.Count;
        s_held = null;
        s_pair = null;
        s_alone = null;
        s_offered = false;
        s_pairPauses = 0;
        s_activity?.Close();
        s_activity = null;
        s_starting = StartingArea.None;
        s_chosen = System.Array.Empty<Island>();
        s_zones = null;
        s_explored = new HashSet<Vector2s>();
        s_wentBack.Clear();
        s_reach = new Dictionary<int, HashSet<Vector2s>>();
        s_heldForPlayers = new HashSet<int>();
        s_sessionClock.Stop();
        s_heldForMemory = false;
        CheckpointWriter.Close();
        NetworkCutoff.EndStaged();
        RoadNetworkGenerator.ReleaseWorkerSnapshot();
        RoadParallel.EndBudget();
        // The registrations asked for while the queue held (RoadNetworkGenerator.RegisterLocation) apply now.
        RoadNetworkGenerator.ApplyPendingRegistrations();
    }

    /// <summary>The rows of the islands being built in the background and of those last built in their slots (the panel's, after
    /// the run's own: RoadIslandProgress.Background), claimed by each attempt's island body (GenerationWork.BuildIsland), from
    /// the session's taking (<see cref="Take"/>) to its letting go (<see cref="Release"/>); null without one.</summary>
    internal static RoadIslandActivity? Activity => s_activity;
    private static RoadIslandActivity? s_activity;

    /// <summary>The background's rows for the panel (<see cref="Activity"/>): every slot, so their count stays as the session took
    /// them (the panel shows those an island claimed); none without a session.</summary>
    internal static IEnumerable<RoadIslandProgress> Rows => s_activity?.Snapshot() ?? Enumerable.Empty<RoadIslandProgress>();

    /// <summary>How many of the held run's islands are still left for later (a queue prepared again: its saved count); 0 when no
    /// queue holds a session.</summary>
    internal static int Left => s_held?.Later.Count ?? (s_resume != null ? s_resumeLeft : 0);

    /// <summary>The held queue as the hosted start's panel counts it (RoadLifecycleManager's wait for Play now), main thread:
    /// <see cref="Total"/> the run's chosen islands (fixed when it was prepared), <see cref="Left"/> those still left for later,
    /// the ones being built among them counted once (an island cancelled and built again stays one), <see cref="Failed"/> every
    /// island of the run that failed (the first load's too). Null when no queue holds a session.</summary>
    internal sealed record QueueCounts(int Total, int Left, int Failed)
    {
        /// <summary>The islands finished: published, or failed.</summary>
        internal int Finished => Total - Left;
    }

    /// <inheritdoc cref="QueueCounts"/>
    internal static QueueCounts? Counts =>
        s_held is RoadNetworkGenerator.GenerationWork work ? new QueueCounts(work.Islands.Count, work.Later.Count, work.FailedIslands.Count) : null;

    /// <summary>How long islands were being built this session: stopped while none is (every one waits for players, a manual road) and
    /// while they are paused for a low frame rate, so it is what an island takes, however long the queue stood still.</summary>
    private static readonly System.Diagnostics.Stopwatch s_sessionClock = new();
    private static int s_sessionBuiltCount;
    private static double s_sessionBuiltSecondsSum;
    /// <summary>The islands of the last queue this world's session held, and those that failed (<see cref="Release"/>); 0 where none was.</summary>
    private static int s_lastTotalIslands;
    private static int s_lastFailedIslands;

    internal static bool HeldForMemory => s_heldForMemory;
    internal static int HeldForPlayersCount => s_heldForPlayers.Count;
    internal static string? ResumeStage => s_resume?.Stage;
    internal static int ResumeLeft => s_resume != null ? s_resumeLeft : 0;
    internal static double SessionElapsedSeconds => s_sessionClock.Elapsed.TotalSeconds;
    internal static int SessionCompletedIslands => s_sessionBuiltCount;
    internal static double SessionCompletedSecondsSum => s_sessionBuiltSecondsSum;
    internal static int LastKnownTotalIslands => s_held?.Islands.Count ?? s_lastTotalIslands;
    internal static int LastKnownFailedIslands => s_held?.FailedIslands.Count ?? s_lastFailedIslands;

    /// <summary>The islands being built (not those done and waiting to be published, <see cref="DoneWaiting"/>), how long each has
    /// been, and why it stops where it was told to (<see cref="Attempt.Stopping"/>). Main thread.</summary>
    internal static List<(int Tag, double ElapsedSeconds, string? Stopping)> BuildingSummary() =>
        Building.Where(a => !a.Work.IsCompleted).Select(a => (a.Tag, a.Clock.Elapsed.TotalSeconds, a.Stopping)).ToList();

    /// <summary>The islands built and not yet published (they wait for the starting area). Main thread.</summary>
    internal static int DoneWaiting => Building.Count(a => a.Work.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && !a.Stop.IsCancellationRequested);

    /// <summary>Why an operator's run (road_generate, road_regen_islands) or the stair gallery's append may not start while a staged queue
    /// holds (<see cref="Holds"/>), or null: the one text every refusal of the queue says. Then, while an island whose
    /// forgetting failed stays hidden (<see cref="Forget"/>), until the network is loaded again.</summary>
    internal static string? Refusal => Holds ? $"Background road generation is running ({Left} island(s) left)"
        : CrossIslandReads.AnyHidden ? "A staged island could not be forgotten (see the log); road generation waits until the network is loaded again"
        : null;

    /// <summary>Whether the queue was stopped for the game going (<see cref="Stop"/>, <see cref="TellStop"/>).</summary>
    internal static bool Stopped => s_stopped;

    /// <summary>Why a manual road may not start even by pausing background islands (the game is leaving, the starting area is
    /// still being published, or a saved queue is being prepared again), or null. Main thread.</summary>
    internal static string? ManualRoadNonPausableRefusal =>
        s_stopped ? "Background road generation is stopping for the game to leave"
        : StartingAreaPending ? "Background road generation is still finishing the starting area"
        : s_resume != null ? $"Background road generation is preparing its islands again ({Left} island(s) left); manual roads wait until it starts building"
        : null;

    /// <summary>Why no manual road's work may start immediately now while a staged queue holds (manual roads on islands
    /// that are done, refused only for islands still generating or waiting), or null: while the game is leaving, the starting
    /// area is still publishing, a saved queue is prepared again, an island is being built, or a stopped island's cleanup is
    /// pending (a manual road's search and commit are a worker and a network write of their own; <see cref="PauseForManualRoad"/>
    /// pauses in-flight background islands at their checkpoints so manual roads on finished islands work on the first try, and
    /// <see cref="Tick"/> starts none while one is in flight, ManualRoads.Busy). The island it is on and the land it reaches
    /// are asked apart (<see cref="ManualRoadRefusalOn"/>, <see cref="ManualRoadRefusalReaching"/>). Part of the one admission,
    /// ManualRoads.Admits.</summary>
    internal static string? ManualRoadRefusal =>
        ManualRoadNonPausableRefusal
        ?? (Building.Count > 0 ? $"Background road generation is building island {string.Join(", ", Building.Select(a => a.Tag))} now ({Left} island(s) left); a manual road on a finished island can be made once it is done"
        : s_toForget.Count > 0 ? $"Background road generation is finishing cleanup for island {string.Join(", ", s_toForget.Keys.OrderBy(k => k))}"
        : null);

    /// <summary>
    /// Pauses any background island(s) currently being built so a manual road on a finished island can run safely without
    /// concurrent writes to shared stores, keeping their checkpoints on the disk so they resume once the manual road finishes.
    /// Returns a player-facing status line when the manual road must wait for background island(s) to finish stopping and
    /// draining, or null when no background island is building and any pending forgets have drained (ready immediately).
    /// Throws if a non-pausable staged state holds (<see cref="ManualRoadNonPausableRefusal"/>). Main thread.
    /// </summary>
    internal static string? PauseForManualRoad()
    {
        if (ManualRoadNonPausableRefusal is string blocked) throw new System.InvalidOperationException(blocked);
        ForgetWaiting();
        IReadOnlyList<Attempt> building = Building;
        if (building.Count == 0) return null;
        var pausing = new List<int>();
        var finishing = new List<int>();
        foreach (Attempt attempt in building)
        {
            if (attempt.Work.IsCompleted) { finishing.Add(attempt.Tag); continue; }
            attempt.KeepCheckpoints = true;
            attempt.Stop.Cancel();
            pausing.Add(attempt.Tag);
        }
        if (pausing.Count > 0)
        {
            string line = pausing.Count == 1
                ? $"Pausing background island {pausing[0]} at its checkpoint to plan your manual road..."
                : $"Pausing background islands {string.Join(", ", pausing)} at their checkpoints to plan your manual road...";
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Manual road: {line}");
            return line + " road_mark cancel stops it.";
        }
        string waitLine = finishing.Count == 1
            ? $"Finishing background island {finishing[0]} before planning your manual road..."
            : $"Finishing background islands {string.Join(", ", finishing)} before planning your manual road...";
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Manual road: {waitLine}");
        return waitLine + " road_mark cancel stops it.";
    }

    /// <summary>Drains any completed paused attempts when no held session is ticking them (e.g. direct test starts) and runs
    /// pending forgets once none builds. Called by ManualRoads.Tick while waiting for a staged pause. Main thread.</summary>
    internal static void StepManualRoadPause()
    {
        if (s_stopped) return;
        if (s_held == null)
        {
            foreach (Attempt attempt in Building)
                if (attempt.KeepCheckpoints && attempt.Work.IsCompleted) { Drain(attempt); break; }
        }
        ForgetWaiting();
    }

    /// <summary>Synchronous pause and drain for callers running without a frame loop (unit tests with OffMainThread unset):
    /// pauses in-flight background islands keeping their checkpoints, waits for them to stop, finishes/drains them, and drains
    /// pending forgets so shared stores are clean before the manual road starts. Main thread.</summary>
    internal static void PauseAndDrainForManualRoad()
    {
        if (PauseForManualRoad() == null) return;
        RoadNetworkGenerator.GenerationWork? work = s_held;
        foreach (Attempt attempt in Building.ToArray())
        {
            try { attempt.Work.Wait(); } catch (System.AggregateException) { }
            if (work != null) Finish(work, attempt);
            else Drain(attempt);
        }
        ForgetWaiting();
    }

    /// <summary>What the island of <paramref name="attempt"/>, whose work has ended, failed of: noted by its body
    /// (GenerationWork.FailedIslands), or its work's fault; null where it did not or was only stopped, however many of its
    /// threads the stop ended at once. <paramref name="refused"/>: it ended on a checkpoint that could not be built on
    /// (CheckpointWriter.Refused).</summary>
    private static System.Exception? FaultOf(Attempt attempt, RoadNetworkGenerator.GenerationWork? work, out bool refused)
    {
        refused = false;
        System.Exception? fault = null;
        if (work != null)
            foreach (var failed in work.FailedIslands)
                if (failed.number == attempt.Tag) fault = failed.error;
        if (attempt.Work.Exception is System.AggregateException error)
            foreach (System.Exception e in error.Flatten().InnerExceptions)
                if (e is CheckpointWriter.Refused) refused = true;
                else if (e is not System.OperationCanceledException) fault ??= e;
        return fault;
    }

    /// <summary>Why a manual road whose first waypoint is <paramref name="at"/> may not be made: the island there still waits for
    /// the queue (one left for later, never built yet), or null.</summary>
    internal static string? ManualRoadRefusalOn(Vector2 at)
    {
        RoadNetworkGenerator.GenerationWork? work = s_held;
        if (work == null) return null;
        foreach (int place in work.Later)
            if (s_chosen[place].ContainsPoint(at.x, at.y))
                return $"This island is still waiting for background road generation ({Left} island(s) left); manual roads on it can be made once it is built";
        return null;
    }

    /// <summary>Why a manual road that writes <paramref name="zones"/> may not be committed: they reach the land of an island
    /// the queue has not built yet (its <see cref="Reach"/>: that island is planned without the road, and its roads would be
    /// laid beside or over it), or null. The conservative answer for a road on a finished island near a waiting one.</summary>
    internal static string? ManualRoadRefusalReaching(IEnumerable<Vector2s> zones)
    {
        RoadNetworkGenerator.GenerationWork? work = s_held;
        if (work == null) return null;
        var written = new HashSet<Vector2s>(zones);
        foreach (int place in work.Later.OrderBy(p => p))
            if (written.Overlaps(ReachOf(work, place)))
                return $"This road would reach the land of island {place + 1}, which background road generation has not built yet ({Left} island(s) left); it can be made once that island is built";
        return null;
    }

    /// <summary>What road_staged says of the staged queue, main thread: on the server, the islands left of the chosen list, how
    /// many failed, the island being built and for how long, or why none is (the host not spawned yet, every island left
    /// waiting for players to leave), a saved queue being prepared again, or that none runs; on a client, that the server
    /// builds them.</summary>
    internal static string Status
    {
        get
        {
            if (!RoadLifecycleManager.HoldsTheNetwork) return "Staged generation runs on the server: ask road_staged there.";
            if (s_resume != null) return $"Staged generation: the saved queue is being prepared again ({s_resumeLeft} island(s) left; {s_resume.Stage}).";
            RoadNetworkGenerator.GenerationWork? work = s_held;
            if (work == null) return "No staged generation is running.";
            IReadOnlyList<Attempt> running = Building;
            string now = running.Count > 0
                ? "building " + string.Join(", ", running.Select(a => System.FormattableString.Invariant(
                    $"island {a.Tag} for {a.Clock.Elapsed.TotalSeconds:F0} s")))
                  + (running.Select(a => a.Stopping).FirstOrDefault(s => s != null) is string why ? ", " + why
                     : RoadParallel.Paused ? ", paused while the frame rate is low" : "")
                : ManualRoads.Busy ? "paused for a manual road"
                : s_heldForPlayers.Count > 0 && s_heldForPlayers.Count == work.Later.Count ? "nothing building: every island left waits for players to leave"
                : "nothing building yet";
            string waits = s_heldForPlayers.Count > 0 ? $"; {s_heldForPlayers.Count} wait for players to leave" : "";
            return $"Staged generation: {work.Later.Count} of the {work.Islands.Count} chosen island(s) left, {work.FailedIslands.Count} failed; {now}{waits}.";
        }
    }

    /// <summary>A staged queue emptied this session (<see cref="Tick"/>): the next save clears its record (an empty array). Reset
    /// once the session ends (<see cref="End"/>). Main thread.</summary>
    private static bool s_finished;

    /// <summary>
    /// The game going (RoadLifecycleManager.CancelAndDrain, from Game.Shutdown's prefix, before the quit's save): every island
    /// being built told to stop at once and joined (each stays waiting, its checkpoints kept: what it built still holds), and
    /// nothing started or prepared after (<see cref="Tick"/>), the queue kept so the quit's save still writes its record as it
    /// stands (<see cref="BeforeSave"/>); the session ends with the network (<see cref="End"/>, from
    /// RoadNetworkGenerator.ResetData). What they built stays hidden, not forgotten: a save reads only published work
    /// (CrossIslandReads), and the network it was written into ends with the session (End lets go of every hidden island), so
    /// the quit waits for no forgetting. A logout tells them first and lets the frames go on until they have stopped
    /// (StagedLogout), so this wait is then none. Said with, for each island, when it read its stop and when its work ended
    /// (since they were told), and how long the game waited here. Main thread.
    /// </summary>
    internal static void Stop()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyList<Attempt> stopping = Building;
        TellStop();
        StopAll();
        if (stopping.Count == 0) return;
        long told = stopping.Min(a => a.StopTold);
        string Ms(long at) => System.FormattableString.Invariant($"{(at - told) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms");
        string Timing(Attempt a) => a.Ended <= told ? $"island {a.Tag}: had already ended"
            : $"island {a.Tag}: " + (a.StopSeen != 0 ? $"read its stop at {Ms(a.StopSeen)}" : "never read its stop") + $", ended at {Ms(a.Ended)}";
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(System.FormattableString.Invariant(
            $"Staged generation stopped for the game going: {stopping.Count} island(s) being built stopped, the last {Ms(System.Math.Max(told, stopping.Max(a => a.Ended)))} after they were told ({string.Join("; ", stopping.Select(Timing))}); the game waited {waited.Elapsed.TotalMilliseconds:F0} ms for them; each is built on from its last checkpoint after a load"));
    }

    /// <summary>
    /// The game going, told ahead of its wait (StagedLogout, before a logout's shutdown): every island being built told to stop
    /// at once, each telling's time kept for <see cref="Stop"/>'s line, and nothing started, published or prepared from then on
    /// (<see cref="Tick"/>, <see cref="BeforeSave"/>). Nothing is joined: the frames go on while the islands stop
    /// (<see cref="StillStopping"/>), and <see cref="Stop"/> joins them. Whether any still runs. Main thread.
    /// </summary>
    internal static bool TellStop()
    {
        s_stopped = true;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (Attempt attempt in Building)
        {
            if (attempt.StopTold == 0) attempt.StopTold = now;
            attempt.Stop.Cancel();
        }
        return StillStopping > 0;
    }

    /// <summary>How many of <see cref="Building"/> still work: not those done and waiting to be published, nor, once told to stop
    /// (<see cref="TellStop"/>), those that have stopped. Main thread.</summary>
    internal static int StillStopping => Building.Count(a => !a.Work.IsCompleted);

    /// <summary>The queue was stopped for the game going (<see cref="Stop"/>) until its session ends. Main thread.</summary>
    private static bool s_stopped;

    /// <summary>
    /// The save's seam (RoadLifecycleManager.OnPrepareSave, an autosave or the quit's save), main thread, before the network is
    /// saved: the island being built is published if its work has ended (<see cref="Finish"/>), else left building
    /// (a save holds only published islands, and every saved record reads only published work, CrossIslandReads, so the island
    /// in flight is in no saved byte; it is still in the queue, so the record saves it waiting and a reload builds it again);
    /// then the queue's record is saved (<see cref="Record"/>). A queue that emptied this session clears it and deletes its checkpoints. With no queue run
    /// this session, a saved queue kept as it was (being prepared again, or its preparation refused, <see cref="s_kept"/>) is written again
    /// with the zones explored since; with none, nothing is written (a session on a world with no saved queue writes nothing).
    /// </summary>
    internal static void BeforeSave()
    {
        // The starting area not published yet: the save holds no network of the run, so no queue record either (as before the
        // queue takes the session), and nothing is published ahead of it.
        if (StartingAreaPending) return;
        RoadNetworkGenerator.GenerationWork? work = s_held;
        if (work == null)
        {
            if (s_kept is StagedQueueRecord kept)
            {
                RoadNetworkPersistence.SaveStagedQueue(kept.WithExplored(s_explored).Serialize());
                // Its islands' builds the loaded save continued from (its run not taken yet).
                Anchor(tag => kept.Islands.Any(i => i.Number == tag));
            }
            else if (s_finished)
            {
                // No island is left to build on the checkpoints (the queue's writer closed when it finished, Release): the
                // record is cleared and the checkpoint folder deleted with it.
                RoadNetworkPersistence.SaveStagedQueue(System.Array.Empty<byte>());
                DeleteCheckpoints();
            }
            if (s_unread) KeepExploredApart();
            s_finished = false;
            return;
        }
        // Told to stop for the game going (TellStop): none is published or let go of here; the quit's Stop joins them.
        if (!s_stopped) foreach (Attempt attempt in Building) Finish(work, attempt);
        RoadNetworkPersistence.SaveStagedQueue(Record(work).Serialize());
        // Each island the record keeps waiting continues from its build this session: one being built, one stopped for the game
        // going (the quit's save, after the drain, is one it continues from), or one the loaded save continued from
        // and no attempt built on yet. Which of its checkpoints still holds is asked as it is built on (CheckpointWriter.BuildsOn).
        Anchor(tag => work.Later.Contains(tag - 1));
        // A checkpoint the disk refused is tried again (CheckpointWriter: stalled until it is written).
        CheckpointWriter.Retry();
    }

    /// <summary>The save being prepared given a fresh id (RoadNetworkPersistence.SaveSaveId: this server's alone,
    /// never sent), beside the queue's record it saves, and anchored to the islands' builds it continues from
    /// (CheckpointWriter.Saved, <paramref name="keeps"/>): checkpoints are built on after a load only from the exact save they
    /// continue from. Main thread.</summary>
    private static void Anchor(System.Func<int, bool> keeps)
    {
        var save = System.Guid.NewGuid();
        RoadNetworkPersistence.SaveSaveId(save);
        CheckpointWriter.Saved(save, keeps);
    }

#if ROADS_TESTS
    /// <summary>Run on an island's worker before its build (<see cref="StartLater"/>): a test holds the build there.</summary>
    internal static System.Action? BeforeLaterBuildForTests;
#endif

    /// <summary>The queue's record (StagedQueueRecord) as it stands: the published network's version, the run's settings and
    /// chosen count, each island still waiting (its number, centre, cells, pitch share, destinations and pool), the failed
    /// numbers, the zones explored while islands waited. Main thread.</summary>
    internal static StagedQueueRecord Record(RoadNetworkGenerator.GenerationWork work)
    {
        float[] shares = work.PitchShares();
        int[] later = work.Later.OrderBy(p => p).ToArray();
        var waiting = later.Select(place =>
        {
            RoadNetworkGenerator.IslandWork island = work.Islands[place];
            return new StagedQueueRecord.Waiting(place + 1, island.Island.Center, island.Island.CellCount, shares[place],
                island.Locations, island.Candidates);
        }).ToList();
        return new StagedQueueRecord(RoadSpatialGrid.RoadNetworkVersion, work.Rules, work.Islands.Count, waiting,
            // One that failed and is not let go of yet (LetGoOf) waits.
            work.FailedIslands.Select(f => f.number).Where(n => !later.Contains(n - 1)).OrderBy(n => n).ToList(),
            s_explored.OrderBy(z => z.x).ThenBy(z => z.y).ToList());
    }

    /// <summary>The staged session ended with the network it builds on, on the main thread (RoadLifecycleManager.CancelAndDrain:
    /// the game going, the world unloaded; RoadNetworkGenerator.ResetData): the islands being built stopped (what they built goes with the network), every hidden island
    /// let go of, the session released (a queue that emptied no longer clears its record: the session is over). Nothing where
    /// none is held.</summary>
    internal static void End()
    {
        StopAll();
        if (CrossIslandReads.AnyHidden) CrossIslandReads.EndStaging();
        Release();
        CheckpointWriter.Close();
        if (s_resume != null)
        {
            s_resume.Dispose();
            s_resume = null;
            RoadNetworkGenerator.ReleaseGenerationResources();
        }
        s_finished = false;
        s_unread = false;
        s_stopped = false;
        s_starting = StartingArea.None;
        s_unforgotten.Clear();
        s_toForget.Clear();
        s_kept = null;
        s_lastTotalIslands = s_lastFailedIslands = s_sessionBuiltCount = 0;
        s_sessionBuiltSecondsSum = 0;
        s_sessionClock.Reset();
        s_explored = new HashSet<Vector2s>();
        s_wentBack.Clear();
        RoadNetworkGenerator.ApplyPendingRegistrations();
    }

    /// <summary>
    /// The staged queue's frame (the plugin's Update, after RoadLifecycleManager.Tick), main thread: the island being built
    /// published or forgotten once its work ends (<see cref="Finish"/>); with none running, the next island left for later
    /// started (<see cref="Next"/>: the nearest a player, or the world's centre until one is in, never one a
    /// player is about to explore, <see cref="AboutToGenerate"/>), or, the queue empty, the session let go of. Nothing starts while
    /// <paramref name="players"/> is null (a host with a screen not yet spawned and not waiting to play: between Play now and
    /// its spawn, RoadLifecycleManager.WaitingToPlay), nor a saved queue's preparation
    /// (<see cref="Resume"/>, stepped here first). A world gone under the queue ends it.
    /// </summary>
    internal static void Tick(IReadOnlyList<(float x, float z)>? players)
    {
        // A saved queue prepared again first (Resume), from the host's spawn on, as an island is built.
        if (s_stopped) return;
        if (s_resume != null) { if (players != null) Prepare(); return; }
        RoadNetworkGenerator.GenerationWork? work = s_held;
        if (work == null) return;
        if (!ReferenceEquals(work.World, WorldGenerator.instance) || !ReferenceEquals(s_zones, ZoneSystem.instance)) { End(); return; }
        if (StillStopping > 0 && !RoadParallel.Paused) s_sessionClock.Start(); else s_sessionClock.Stop();
        ForgetWaiting();
        // The run's starting area not published yet (TakeStarting): islands left for later only start, none is published ahead of it.
        if (s_starting == StartingArea.Built) return;
        // One island published a frame (its publish is main-thread work); the others' wait for the next frames.
        if (s_starting == StartingArea.None)
            foreach (Attempt running in Building)
                if (running.Work.IsCompleted) { Finish(work, running); return; }
        if (work.Later.Count == 0)
        {
            // The network is whole now: its staircase ends surveyed once, as an all-first run surveys them at its end.
            RoadNetworkGenerator.LogStairEnds(work.Rules);
            Release();
            s_finished = true;
            int failed = work.FailedIslands.Count;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(failed == 0 ? "Staged generation finished: every island left for later is built"
                : $"Staged generation finished: {failed} island(s) of the run failed and have no roads (road_regen_islands builds them again); every other island is built");
            return;
        }
        // A manual road's search or commit in flight (ManualRoads.Busy) goes first: no island starts under it (ManualRoadRefusal).
        CheckPair();
        if (players == null || ManualRoads.Busy || !MayStartAnother(work, players.Count > 0, out bool paired)) return;
        IReadOnlyList<Attempt> building = Building;
        HashSet<Vector2s> exploring = AboutToGenerate(players, ZoneSystem.instance);
        int next = Next(s_chosen, work.Later, work.Slowness, players, place => building.Any(a => a.Tag == place + 1) || Waits(work, place, exploring, players.Count > 0));
        if (next >= 0)
        {
            Attempt attempt = StartLater(work, next, paired);
            s_offered = false;
            if (paired)
            {
                s_pair = attempt;
                s_heldForMemory = false;
                s_pairLow = 0;
                s_pairCheck = Now;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Staged island {attempt.Tag} shares the background workers under macOS memory monitoring");
            }
        }
    }

    /// <summary>The second island let start by <see cref="GenerationMemory.PairRoomNow"/>, watched by <see cref="CheckPair"/>. Main
    /// thread, as all of the pair's state.</summary>
    private static Attempt? s_pair;
    /// <summary>The island that goes on alone since the second one beside it was paused for memory (<see cref="CheckPair"/>): no other
    /// starts, however much memory is free, until its attempt has ended (<see cref="MayStartAnother"/>).</summary>
    private static Attempt? s_alone;
    /// <summary>A start was offered at the last memory read and no island has taken it.</summary>
    private static bool s_offered;
    /// <summary>Pauses for memory in this queue: each doubles how long a first island runs before the next pair (<see cref="PairWait"/>).</summary>
    private static int s_pairPauses;
    private static int s_pairLow;
    private static long s_pairCheck;
    /// <summary>Low readings in a row, a second apart, that pause the second island.</summary>
    internal const int PairLowReads = 3;

    /// <summary>The second island watched once a second: paused at once where there is no room (critical pressure),
    /// or after <see cref="PairLowReads"/> low or failed readings in a row. The older island goes on alone
    /// (<see cref="s_alone"/>); the paused one stays in the queue and builds on from its checkpoint once that one has ended. No
    /// longer watched once either is done or told to stop: the other builds alone, and that stop is no pause for memory. Main thread.</summary>
    private static void CheckPair()
    {
        Attempt? second = s_pair;
        if (second == null) return;
        if (Building.Count < 2 || Building[1] != second || !Building[0].Working || !second.Working) { s_pair = null; return; }
        if (Since(s_pairCheck) < 1) return;
        s_pairCheck = Now;
        GenerationMemory.PairRoom room = GenerationMemory.PairRoomNow(GenerationMemory.AvailableBytes(), false);
        if (room == GenerationMemory.PairRoom.Fits) { s_pairLow = 0; return; }
        if (room == GenerationMemory.PairRoom.Low && ++s_pairLow < PairLowReads) return;
        s_pair = null;
        s_alone = Building[0];
        s_heldForMemory = true;
        s_pairPauses++;
        second.PausedForMemory = second.KeepCheckpoints = true;
        second.Stop.Cancel();
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Staged island {second.Tag} paused for memory; it goes on, from its checkpoint if it has one, once island {Building[0].Tag} is done");
    }

    /// <summary>Whether one more island left for later may start beside those being built: the background budget
    /// has room for it (RoadParallel.AnotherIsland: spare workers beyond what the islands built use, not paused for a low frame
    /// rate), and, with any being built, the machine's memory holds one more (GenerationMemory.OneMoreFits, the first load's
    /// island admission's rule; said once per wait). Beside the run's islands (a staged first load's starting area,
    /// <see cref="TakeStarting"/>) only once every one of those is let start (its admission, GenerationWork.RunIslandsToStart),
    /// so none of them waits behind an island left for later, and the memory counts those of them still being built. None beside an
    /// island that goes on alone after a pause for memory (<see cref="s_alone"/>). An island that
    /// is done and waits to be published counts for neither, as a published one: it uses no worker, and the memory available is
    /// read with what it holds already taken.
    /// <paramref name="paired"/>: let start as the watched second island (<see cref="GenerationMemory.PairRoomNow"/>,
    /// <see cref="CheckPair"/>), only once a player is in, the starting area is published and the first island has run <see cref="PairWait"/>.
    /// Main thread.</summary>
    private static bool MayStartAnother(RoadNetworkGenerator.GenerationWork work, bool playing, out bool paired)
    {
        paired = false;
        int running = StillStopping;
        // Nor while the disk refuses checkpoints (CheckpointWriter.Stalled): the queue does not advance past what it cannot keep.
        if (s_toForget.Count > 0 || CheckpointWriter.Stalled != null || !RoadParallel.AnotherIsland(running)) return false;
        if (s_alone is { Drained: false }) return false;
        s_alone = null;
        int beside = 0;
        if (s_starting == StartingArea.Building)
        {
            if (work.RunIslandsToStart is not int toStart || toStart > 0) return false;
            beside = work.RunAdmission!.Building;
        }
        running += beside;
        if (running == 0) { s_heldForMemory = false; return true; }
        // Read at most once a second while it holds them back, or offers a start no island takes (every one waits for players).
        if ((s_heldForMemory || s_offered) && Since(s_memoryRead) < 1) return false;
        s_memoryRead = Now;
        s_offered = false;
        long? available = GenerationMemory.AvailableBytes();
        if (GenerationMemory.OneMoreFits(available, running)) { s_heldForMemory = false; return s_offered = true; }
        // A pair is the only two of Building (CheckPair): none starts while a done one is still to be published.
        if (playing && s_starting == StartingArea.None && running == 1 && Building.Count == 1 &&
            Since(Building[0].Started) >= PairWait &&
            GenerationMemory.PairRoomNow(available, true) == GenerationMemory.PairRoom.Fits)
        {
            paired = s_offered = true;
            return true;
        }
        if (!s_heldForMemory)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Staged generation: the next island waits for memory: {GenerationMemory.Needs(available, running)}");
        s_heldForMemory = true;
        return false;
    }

    /// <summary>How long the first island has run before a second may start beside it as a pair (<see cref="MayStartAnother"/>).</summary>
#if ROADS_TESTS
    internal static double PairAfterSeconds = 60;
#else
    private const double PairAfterSeconds = 60;
#endif
    /// <summary><see cref="PairAfterSeconds"/>, doubled by every pause for memory in this queue: a machine that stays short soon builds
    /// one island at a time.</summary>
    private static double PairWait => PairAfterSeconds * System.Math.Pow(2, s_pairPauses);

    /// <summary>Whether the queue said it waits for memory (<see cref="MayStartAnother"/>), until one more fits. Main thread.</summary>
    private static bool s_heldForMemory;
    private static long s_memoryRead;

#if ROADS_TESTS
    internal static System.Func<long>? ClockForTests;
    private static long Now => ClockForTests?.Invoke() ?? System.Diagnostics.Stopwatch.GetTimestamp();
#else
    private static long Now => System.Diagnostics.Stopwatch.GetTimestamp();
#endif
    /// <summary>The seconds since <paramref name="then"/>, by the clock the queue's reads of the memory and its pairs go by.</summary>
    internal static double Since(long then) => (Now - then) / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Whether the island in place <paramref name="place"/> waits for players: the game is about to generate a zone of its
    /// reach (<paramref name="exploring"/>, <see cref="AboutToGenerate"/>), or it went back and, with players in the world
    /// (<paramref name="playing"/>), one was explored less than <see cref="SettlesAfter"/> ago. Said once per wait.</summary>
    private static bool Waits(RoadNetworkGenerator.GenerationWork work, int place, HashSet<Vector2s> exploring, bool playing)
    {
        bool settling = playing && s_wentBack.TryGetValue(place, out System.Diagnostics.Stopwatch? since) && since.Elapsed.TotalSeconds < SettlesAfter;
        if (!settling && !ReachOf(work, place).Overlaps(exploring)) { s_heldForPlayers.Remove(place); return false; }
        if (s_heldForPlayers.Add(place))
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"Staged island {place + 1} (id {work.Islands[place].Island.Id}) waits: a player explores new land of it; built once nobody does");
        return true;
    }

    /// <summary>Of the places <paramref name="later"/> in <paramref name="chosen"/>, the island built next,
    /// never one that <paramref name="waits"/> (a player about to explore new land of it, <see cref="AboutToGenerate"/>). Before
    /// any player is in the world (<paramref name="players"/> empty: a hosted world's host waiting to play, a dedicated server
    /// nobody joined) the one with a land cell's centre nearest the world's centre, where a new player starts; once a player is in,
    /// the one nearest any of <paramref name="players"/> (RoadRockPolicy.NearestReferenceDistanceSquared). Ties go to the slowest to
    /// build (RoadNetworkGenerator.GenerationWork.SlowestFirst by <paramref name="weight"/>). An island sent back by a
    /// zone explored under its build keeps its place. Islands keep their
    /// numbers, so the order changes no road. -1 when every one waits.</summary>
    internal static int Next(IReadOnlyList<Island> chosen, IEnumerable<int> later, System.Func<int, (int mistlands, int steep)> weight,
        IReadOnlyList<(float x, float z)> players, System.Func<int, bool> waits)
    {
        // By the box round each island's land, which no cell of it is nearer than: once a box is farther than the nearest island so far,
        // the cells of the rest are not read. The place in the slowest-first order settles a tie.
        var boxes = new List<(float distance, int turn, int place)>();
        int turns = 0;
        foreach (int place in RoadNetworkGenerator.GenerationWork.SlowestFirst(later, weight))
            if (!waits(place)) boxes.Add((RoadRockPolicy.NearestReferenceDistanceSquared(players, chosen[place].Min, chosen[place].Max), turns++, place));
        boxes.Sort();
        int best = -1, bestTurn = 0;
        float bestDistance = float.PositiveInfinity;
        foreach (var (box, turn, place) in boxes)
        {
            if (best >= 0 && box > bestDistance) break;
            Island island = chosen[place];
            float distance = float.PositiveInfinity;
            foreach (Vector2Int cell in island.Cells)
            {
#if ROADS_TESTS
                NextCellsForTests++;
#endif
                Vector2 centre = island.CellToWorld(cell);
                distance = Mathf.Min(distance, RoadRockPolicy.NearestReferenceDistanceSquared(players, centre.x, centre.y));
            }
            if (best < 0 || distance < bestDistance || distance == bestDistance && turn < bestTurn) { best = place; bestDistance = distance; bestTurn = turn; }
        }
        return best;
    }

#if ROADS_TESTS
    /// <summary>How many land cells <see cref="Next"/> has read.</summary>
    internal static long NextCellsForTests;
#endif

    /// <summary>
    /// One attempt at building a hidden island off the main thread: its island's number (its tag, never its
    /// detected id), the attempt's generation (a fresh one each attempt, so a late callback of an attempt let go of matches
    /// none), its stop and its work. Started, drained and matched on the main thread only.
    /// </summary>
    internal sealed class Attempt
    {
        internal readonly int Tag;
        internal readonly long Generation;
        /// <summary>The zones a reader must not read while the attempt runs (the island's land, as the starter says).</summary>
        internal readonly System.Func<Vector2s, bool> Affects;
        internal readonly System.Func<Vector2, bool> OnLand;
        internal readonly System.Threading.CancellationTokenSource Stop = new();
        internal System.Threading.Tasks.Task Work = System.Threading.Tasks.Task.CompletedTask;
        /// <summary>Its work goes on and it was not told to stop.</summary>
        internal bool Working => !Work.IsCompleted && !Stop.IsCancellationRequested;
        /// <summary>The attempt's work has ended and been observed, once (<see cref="LetGo"/>).</summary>
        internal bool Drained;
        /// <summary>Stopped while what it built still holds (a pause for a manual road or for memory, <see cref="Drain()"/>): its checkpoints on
        /// the disk are kept, so the island's next attempt builds on from them.</summary>
        internal bool KeepCheckpoints;
        /// <summary>Stopped to pause for memory (<see cref="CheckPair"/>), its checkpoints kept as for a manual road.</summary>
        internal bool PausedForMemory;
        /// <summary>Stopped because a road of it runs through land explored meanwhile (<see cref="GoesBack"/>): its next attempt goes on
        /// from its last checkpoint without such a road. Set on the main thread or its own.</summary>
        internal volatile bool WentBack;
        /// <summary>Why it stops, said to a player (road_staged, the F2 panel), or null while it was not told to.</summary>
        internal string? Stopping => !Stop.IsCancellationRequested ? null : WentBack ? "going back, land of it was explored"
            : PausedForMemory ? "pausing for memory" : KeepCheckpoints ? "pausing for a manual road" : "stopping";
        /// <summary>Every zone the roads it has stored write (<see cref="Stores"/>), those of the checkpoint it built on among them:
        /// added to on its own thread, read on the main thread too. Under its own lock.</summary>
        private readonly HashSet<Vector2s> m_zones = new();
        internal void RunsThrough(IEnumerable<Vector2s> zones) { lock (m_zones) m_zones.UnionWith(zones); }
        internal bool RunsThrough(Vector2s zone) { lock (m_zones) return m_zones.Contains(zone); }
        internal IReadOnlyList<Vector2s> Zones() { lock (m_zones) return m_zones.OrderBy(z => z.x).ThenBy(z => z.y).ToList(); }
        /// <summary>Since the attempt started (<see cref="Status"/>).</summary>
        internal readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        /// <summary>When the attempt started, for <see cref="Since"/>.</summary>
        internal readonly long Started = Now;
        /// <summary>When it was told to stop (<see cref="TellStop"/>), when a worker of it first read that (<see cref="ThrowIfStopped"/>),
        /// and when its work ended: Stopwatch timestamps, 0 for not yet (<see cref="Stop"/>'s line).</summary>
        internal long StopTold, StopSeen, Ended;
        /// <summary>Burial settlement, structure reach, and planned pieces precomputed on the attempt's worker thread before
        /// it returns, consumed by <see cref="RoadNetworkGenerator.PublishStagedIsland"/> on the main thread.</summary>
        internal RoadNetworkGenerator.StagedPublishPrep? Prepared;
        internal Attempt(int tag, long generation, System.Func<Vector2s, bool> affects, System.Func<Vector2, bool> onLand)
        { Tag = tag; Generation = generation; Affects = affects; OnLand = onLand; }
    }

    /// <summary>The attempts being built now (as many as the background budget holds), in the order they started:
    /// replaced whole on the main thread, read by the workers' stop check.</summary>
    private static Attempt[] s_building = System.Array.Empty<Attempt>();
    private static long s_attempts;

    /// <summary>The attempts being built now, in the order they started.</summary>
    internal static IReadOnlyList<Attempt> Building => System.Threading.Volatile.Read(ref s_building);

    /// <summary>The first attempt being built now (the one started first), or null for none.</summary>
    internal static Attempt? Running { get { Attempt[] building = System.Threading.Volatile.Read(ref s_building); return building.Length > 0 ? building[0] : null; } }

    /// <summary>The attempt building island <paramref name="tag"/> now, or null.</summary>
    private static Attempt? BuildingIsland(int tag)
    {
        foreach (Attempt attempt in System.Threading.Volatile.Read(ref s_building))
            if (attempt.Tag == tag) return attempt;
        return null;
    }

    /// <summary>
    /// Island <paramref name="tag"/> hidden (CrossIslandReads.Hide) and <paramref name="work"/> started off the main thread
    /// with the attempt's stop: hidden before anything is scheduled or written. <paramref name="affects"/> names the zones no
    /// reader may read while it runs and <paramref name="onLand"/> its land, for its
    /// discard (<see cref="Drain"/>). Main
    /// thread; one attempt per island at a time, beside those of other islands.
    /// </summary>
    internal static Attempt Start(int tag, System.Func<Vector2s, bool> affects, System.Func<Vector2, bool> onLand,
        System.Action<System.Threading.CancellationToken> work) =>
        Start(tag, affects, onLand, (_, _, stop) => work(stop), buildsOn: false);

    /// <summary><see cref="Start(int, System.Func{Vector2s, bool}, System.Func{Vector2, bool}, System.Action{System.Threading.CancellationToken})"/>,
    /// where <paramref name="buildsOn"/> from the checkpoint its island builds on (CheckpointWriter.BuildsOn, read on the attempt's
    /// own thread and handed to <paramref name="work"/>), its own numbered on from it.</summary>
    private static Attempt Start(int tag, System.Func<Vector2s, bool> affects, System.Func<Vector2, bool> onLand,
        System.Action<Attempt, CheckpointStore.Kept?, System.Threading.CancellationToken> work, bool buildsOn)
    {
        if (BuildingIsland(tag) != null) throw new System.InvalidOperationException($"island {tag} is already being built off the main thread");
        CrossIslandReads.Hide(tag);
        var attempt = new Attempt(tag, ++s_attempts, affects, onLand);
        System.Threading.Volatile.Write(ref s_building, s_building.Append(attempt).ToArray());
        System.Threading.CancellationToken stop = attempt.Stop.Token;
        // The background budget's workers, below normal priority, while the game plays (RoadParallel.BeginBackground).
        // Built with checkpoints where the run has a store (CheckpointWriter.Island), on the attempt's own thread.
        attempt.Work = System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                try
                {
                    stop.ThrowIfCancellationRequested();
                    CheckpointStore.Kept? from = buildsOn ? CheckpointWriter.BuildsOn(tag) : null;
                    if (from?.Zones != null) Stores(attempt, from.Zones);
                    using (CheckpointWriter.Island(tag, attempt.Generation, stop, from?.Number ?? 0, attempt.Zones)) work(attempt, from, stop);
                }
                finally { System.Threading.Volatile.Write(ref attempt.Ended, System.Diagnostics.Stopwatch.GetTimestamp()); }
            },
            System.Threading.CancellationToken.None,
            System.Threading.Tasks.TaskCreationOptions.DenyChildAttach, RoadParallel.BeginBackground());
        return attempt;
    }

    /// <summary>The island in place <paramref name="place"/> of <paramref name="work"/> (one it left for later) started: hidden
    /// under its number, built alone off the main thread through the run's island body (GenerationWork.BuildLater, its stop
    /// the attempt's), planning round the explored land (NetworkCutoff.PlanStaged: what the network leaves alone and the zones
    /// players generated while islands waited), the zones of its <see cref="Reach"/> the ones it is told of as they are explored. Built on from
    /// the last checkpoint that still holds of the build the loaded save continues from or that was stopped this session
    /// (CheckpointWriter.BuildsOn), else from its start. Main thread.</summary>
    internal static Attempt StartLater(RoadNetworkGenerator.GenerationWork work, int place, bool paired = false)
    {
        // Once the run's islands are built, one island at a time prices on the workers it has (a lone island's mode), as manual
        // roads between them do; the background's islands price on their share whatever this says (RoadParallel.PricingWorkers).
        if (!StartingAreaPending) RoadParallel.IslandsRunning = 1;
        Island island = work.Islands[place].Island;
        HashSet<Vector2s> zones = ReachOf(work, place);
        NetworkCutoff.PlanStaged(s_explored);
        s_wentBack.Remove(place);
        Attempt attempt = Start(place + 1, zones.Contains, p => island.ContainsPoint(p.x, p.y), (a, from, stop) =>
        {
#if ROADS_TESTS
            BeforeLaterBuildForTests?.Invoke();
#endif
            RoadNetworkGenerator.StagedPublishPrep? prep = work.BuildLater(place, stop, from, paired);
            System.Threading.Volatile.Write(ref a.Prepared, prep);
        }, buildsOn: true);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Staged island {place + 1} (id {island.Id}) started in the background" +
            (StartingAreaPending ? " beside the starting area" : "") + $" ({Building.Count} being built there now)");
        return attempt;
    }

    /// <summary>
    /// <paramref name="attempt"/> at <paramref name="work"/>'s island, once its work has ended, on the main thread: published
    /// (RoadNetworkGenerator.PublishStagedIsland) when it built and may publish (<see cref="Publishes"/>); forgotten by its tag
    /// and said, with where road_regen_islands builds it again, when it failed (<see cref="Failed"/>: its body noted it, its work faulted, or its publish failed), never
    /// tried again (the build is the same each time); let go of and left waiting when it was stopped, its checkpoints kept where it
    /// yielded to a manual road, was paused for memory or went back (<see cref="GoesBack"/>). An island
    /// published or failed leaves the queue (GenerationWork.Later), the zones explored in its reach left alone from then on
    /// (<see cref="LeavesQueue"/>), before its publish writes any loaded zone. False while its work runs.
    /// </summary>
    internal static bool Finish(RoadNetworkGenerator.GenerationWork work, Attempt attempt)
    {
        if (!attempt.Work.IsCompleted) return false;
        int place = attempt.Tag - 1;
        System.Exception? fault = FaultOf(attempt, work, out _);
        if (fault == null && attempt.Work.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && Publishes(attempt))
        {
            LeavesQueue(work, place);
            fault = RoadNetworkGenerator.PublishStagedIsland(work, attempt.Tag, attempt.OnLand,
                System.Threading.Volatile.Read(ref attempt.Prepared));
            if (fault == null)
            {
                s_sessionBuiltCount++;
                // Its build alone, not its wait to be published.
                s_sessionBuiltSecondsSum += attempt.Clock.Elapsed.TotalSeconds
                    - (System.Diagnostics.Stopwatch.GetTimestamp() - System.Threading.Volatile.Read(ref attempt.Ended)) / (double)System.Diagnostics.Stopwatch.Frequency;
                Shown(attempt);
                return true;
            }
        }
        bool resumes = LetGoOf(attempt, work, fault);
        ForgetWaiting();
        if (resumes && work.Later.Contains(place))
        {
            if (attempt.WentBack) s_wentBack[place] = System.Diagnostics.Stopwatch.StartNew();
            if (attempt.WentBack || !attempt.PausedForMemory)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(attempt.WentBack
                    ? $"Staged island {attempt.Tag} stopped: land one of its roads runs through was explored; it goes on from its last checkpoint without such a road"
                    : $"Staged island {attempt.Tag} paused at its checkpoint for a manual road; resumes once the manual road finishes");
        }
        return true;
    }

    /// <summary>The one failure of an island left for later, on the main thread (<see cref="LetGoOf"/>): its body noted it, its
    /// work faulted, or its publish failed before it joined the network (RoadNetworkGenerator.PublishStagedIsland, which forgot
    /// it). Counted failed (GenerationWork.FailedIslands: road_staged's count, the saved record's failed numbers), said with
    /// where road_regen_islands builds it again, and off the queue (once the starting area is published, <see cref="StartersPublished"/>), which moves on; never tried again. What it
    /// wrote while hidden is forgotten after (<see cref="Forget"/>).</summary>
    private static void Failed(RoadNetworkGenerator.GenerationWork work, int tag, System.Exception fault)
    {
        int place = tag - 1;
        Island island = work.Islands[place].Island;
        if (!work.FailedIslands.Any(f => f.number == tag)) work.FailedIslands.Enqueue((tag, island, fault));
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(RoadNetworkGenerator.FailedIslandLine(work, tag, island, fault));
        if (!StartingAreaPending && work.Later.Contains(place)) LeavesQueue(work, place);
    }

    /// <summary>The island in place <paramref name="place"/> off the queue (published or failed): the zones players explored in
    /// its <see cref="Reach"/> while it waited are left alone by every writer from now on and saved as explored
    /// (NetworkCutoff.ExcludeStaged); it planned round them, so none of its work is there.</summary>
    private static void LeavesQueue(RoadNetworkGenerator.GenerationWork work, int place)
    {
        var reach = new HashSet<Vector2s>(ReachOf(work, place));
        reach.IntersectWith(s_explored);
        NetworkCutoff.ExcludeStaged(reach);
        work.Later.Remove(place);
    }

    /// <summary>The workers' stop check (RoadLifecycleManager.ThrowIfCancellationRequested): on a thread working for the island
    /// being built (its tag, CrossIslandReads.Me, carried into its pricing and layouts laid ahead), whether its attempt was told
    /// to stop. Nothing where no attempt runs.</summary>
    internal static void ThrowIfStopped()
    {
        int me = CrossIslandReads.Me;
        if (me == 0 || BuildingIsland(me) is not Attempt attempt || !attempt.Stop.IsCancellationRequested) return;
        System.Threading.Interlocked.CompareExchange(ref attempt.StopSeen, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
        attempt.Stop.Token.ThrowIfCancellationRequested();
    }

    /// <summary>A pause point of the island being built on this thread (its tag, CrossIslandReads.Me, as <see cref="ThrowIfStopped"/>
    /// reads it), at a step that holds nothing the game's thread may wait for (a pair priced, a road built or joined,
    /// RoadNetworkRouting): while the background is paused for a low frame rate (RoadParallel.Paused), it waits
    /// there until resumed or stopped (a drain wakes it, as a cancel). Nothing off such a thread, and nothing while not paused.</summary>
    internal static void WaitWhilePaused()
    {
        if (!RoadParallel.Paused) return;
        int me = CrossIslandReads.Me;
        if (me != 0 && BuildingIsland(me) is Attempt attempt) RoadParallel.WaitWhilePaused(attempt.Stop.Token);
    }

    /// <summary>Whether this thread works for the island being built off the main thread (its tag, CrossIslandReads.Me, as
    /// <see cref="ThrowIfStopped"/> reads it): its lookups are closed to what preparation missed (LocationLevelling.Sealed),
    /// whatever the game's own lookups do meanwhile.</summary>
    internal static bool WorksOnThisThread
    {
        get
        {
            int me = CrossIslandReads.Me;
            return me != 0 && BuildingIsland(me) != null;
        }
    }

    /// <summary>Whether <paramref name="attempt"/> may publish now (its show, on the main thread): it is the attempt running,
    /// not told to stop, and its island still hidden. A late callback of an attempt let go of matches nothing.</summary>
    internal static bool Publishes(Attempt attempt) =>
        ReferenceEquals(BuildingIsland(attempt.Tag), attempt) && !attempt.Stop.IsCancellationRequested
        && CrossIslandReads.IsHidden(attempt.Tag);

    /// <summary>The published attempt let go of (after its show): nothing left to drain.</summary>
    internal static void Shown(Attempt attempt)
    {
        if (!ReferenceEquals(BuildingIsland(attempt.Tag), attempt)) throw new System.InvalidOperationException("only an attempt being built is shown");
        attempt.Work.Wait();
        LetGo(attempt);
        ForgetWaiting();
    }

    /// <summary>A joined attempt let go of: no attempt runs, its stop and threads disposed, the workers back to their count.</summary>
    private static void LetGo(Attempt attempt)
    {
        attempt.Drained = true;
        System.Threading.Volatile.Write(ref s_building, s_building.Where(a => !ReferenceEquals(a, attempt)).ToArray());
        attempt.Stop.Dispose();
        RoadParallel.EndBackground();
    }

    /// <summary>The one forgetting of a background island that will not be published (main thread, its worker drained): a
    /// cancelled or failed one from <see cref="LetGoOf"/>, or one whose publish failed before it joined the grid
    /// (RoadNetworkGenerator.PublishStagedIsland, <paramref name="folded"/> once its folds began): forgotten by its tag and
    /// land (RoadNetworkGenerator.ForgetStagedIsland), then let go of (CrossIslandReads.Discard). Never throws, so no frame,
    /// zone read or save fails for it. A forgetting that failed leaves the island hidden (what still carries
    /// its tag stays out of every saved byte, peer and other island's read until the network goes), counts it failed
    /// (<see cref="Failed"/>: off the queue, never tried again under that tag, road_regen_islands builds it after a load) and
    /// the queue goes on: every other island reads round a hidden tag as it reads round one being built. What may stay is
    /// refused to every writer that would write over it, operators' runs and the stair gallery (<see cref="Refusal"/>, while
    /// any island is hidden) until the network is loaded again; manual roads on finished islands go on.</summary>
    /// <summary>The islands whose forgetting failed this session (<see cref="Forget"/>): tried once, not again by the drain after.
    /// Main thread; cleared as the session ends (<see cref="End"/>).</summary>
    private static readonly HashSet<int> s_unforgotten = new HashSet<int>();

    /// <summary>The islands whose forgetting waits (<see cref="Forget"/>), hidden until then, by tag: what forgets them and whether
    /// their publish had folded. No island starts while any waits here (<see cref="MayStartAnother"/>), so what they wait for ends
    /// and these go. Main thread.</summary>
    private static readonly Dictionary<int, (System.Func<Vector2, bool> onLand, bool folded)> s_toForget = new();

    /// <summary>The islands whose forgetting need not wait (any longer) forgotten: a hidden island's work goes in place while other
    /// hidden islands are being built (RoadNetworkGenerator.ForgetStagedIslands); what a publish had folded into the network
    /// only once none is, as the held ground and the structure plans are made again with it. None while the run's
    /// islands are built beside them (a staged first load's starting area, <see cref="TakeStarting"/>): those are not hidden.</summary>
    private static void ForgetWaiting()
    {
        if (s_toForget.Count == 0 || s_starting == StartingArea.Building) return;
        bool others = Building.Any(a => !s_toForget.ContainsKey(a.Tag));
        ForgetAll(folded => !folded || !others);
    }

    /// <summary>Every waiting island <paramref name="now"/> takes (whether its publish had folded) forgotten, in one pass over the network however many they are
    /// (RoadNetworkGenerator.ForgetStagedIslands): a road built while several islands are being built stops them all at once.</summary>
    private static void ForgetAll(System.Func<bool, bool> now)
    {
        var going = new List<(int tag, System.Func<Vector2, bool> onLand, bool folded)>();
        foreach (var left in s_toForget.Where(f => now(f.Value.folded)).OrderBy(f => f.Key).ToList())
        {
            s_toForget.Remove(left.Key);
            if (s_unforgotten.Contains(left.Key)) continue;
            try
            {
#if ROADS_TESTS
                RoadNetworkGenerator.StagedPublishStepForTests?.Invoke("forgetting");
#endif
                going.Add((left.Key, left.Value.onLand, left.Value.folded));
            }
            catch (System.Exception error) when (error is not System.OutOfMemoryException) { Unforgotten(left.Key, error); }
        }
        if (going.Count == 0) return;
        try
        {
            RoadNetworkGenerator.ForgetStagedIslands(going);
            foreach (var (tag, _, _) in going) CrossIslandReads.Discard(tag);
        }
        catch (System.Exception error) when (error is not System.OutOfMemoryException) { foreach (var (tag, _, _) in going) Unforgotten(tag, error); }
    }

    internal static void Forget(int tag, System.Func<Vector2, bool> onLand, bool folded)
    {
        if (s_unforgotten.Contains(tag)) return;
        WaitsToBeForgotten(tag, onLand, folded);
        ForgetWaiting();
    }

    private static void WaitsToBeForgotten(int tag, System.Func<Vector2, bool> onLand, bool folded) =>
        s_toForget[tag] = (onLand, folded || s_toForget.TryGetValue(tag, out var was) && was.folded);

    /// <summary>Island <paramref name="tag"/>'s forgetting failed with <paramref name="error"/> (<see cref="Forget"/>, or its
    /// attempt's checkpoints not deleted as it was let go of, <see cref="LetGoOf"/>): it stays hidden, counts failed and is
    /// not tried again this session; the queue goes on.</summary>
    private static void Unforgotten(int tag, System.Exception error)
    {
        if (!CrossIslandReads.IsHidden(tag)) CrossIslandReads.Hide(tag);
        s_unforgotten.Add(tag);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(
            $"Staged island {tag} could not be forgotten; it stays hidden and counts failed, the queue goes on, and operators' runs wait until the network is loaded again: {error}");
        if (s_held is RoadNetworkGenerator.GenerationWork work && tag >= 1 && tag <= work.Islands.Count) Failed(work, tag, error);
    }

    /// <summary>
    /// Every attempt being built let go of while the queue goes on (a run's failed islands left out beside them,
    /// RoadNetworkGenerator.LeaveOutFailedIslands), all told to stop at once, what they built forgotten in one pass: what an island
    /// stopped so built still holds, and it is built on from its last checkpoint once the queue starts it again. Nothing where none runs.
    /// </summary>
    internal static void Drain()
    {
        Attempt[] attempts = Building.ToArray();
        foreach (Attempt attempt in attempts) { attempt.KeepCheckpoints = true; attempt.Stop.Cancel(); }
        foreach (Attempt attempt in attempts) LetGoOf(attempt, s_held);
        ForgetWaiting();
    }

    /// <summary><paramref name="attempt"/> alone let go of (<see cref="LetGoOf"/>), what it built forgotten.</summary>
    internal static void Drain(Attempt attempt)
    {
        LetGoOf(attempt, s_held);
        ForgetWaiting();
    }

    /// <summary>Every attempt being built stopped as the session ends (<see cref="Stop"/>, <see cref="End"/>), all told at once and each
    /// joined, and no more: its island waits as it did, its checkpoints stay, one being written finished by the writer, and what it
    /// built stays hidden until the network goes.</summary>
    private static void StopAll()
    {
        Attempt[] attempts = Building.ToArray();
        foreach (Attempt attempt in attempts) attempt.Stop.Cancel();
        foreach (Attempt attempt in attempts) Join(attempt);
    }

    /// <summary><paramref name="attempt"/> told to stop first (so no late callback publishes it), joined (its work and everything it
    /// waits on run off the main thread and take no lock the main thread holds), a fault other than its stop said.</summary>
    private static void Join(Attempt attempt)
    {
        attempt.Stop.Cancel();
        try { attempt.Work.Wait(); }
        catch (System.AggregateException error)
        {
            foreach (System.Exception e in error.Flatten().InnerExceptions)
                if (e is not System.OperationCanceledException)
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Staged island {attempt.Tag}'s work failed: {e}");
        }
        LetGo(attempt);
    }

    /// <summary>
    /// The one letting go of an attempt that is not published while the session goes on, on the main thread: joined (<see cref="Join"/>),
    /// and what becomes of its island decided, once. It failed, by its body's note or its work's fault (<see cref="FaultOf"/>) or as it
    /// was published (<paramref name="unpublished"/>): counted so, and off the queue (<see cref="Failed"/>). It is built on from its
    /// checkpoints, where it was stopped for that (Attempt.KeepCheckpoints, WentBack), did not fail, ended on no checkpoint that could
    /// not be built on, and still waits in the queue where one holds it (<paramref name="work"/>): they are named for its next attempt
    /// (CheckpointWriter.KeepForResume). Else they are let go of (CheckpointWriter.Forget: none it handed over is put in place from then
    /// on, its files deleted; a delete the disk refuses is a forgetting that failed, <see cref="Unforgotten"/>). What it wrote waits to
    /// be forgotten by its tag (the caller's <see cref="ForgetWaiting"/>). Whether its island is built on. Nothing, and false, where it
    /// is not being built.
    /// </summary>
    private static bool LetGoOf(Attempt attempt, RoadNetworkGenerator.GenerationWork? work, System.Exception? unpublished = null)
    {
        if (!ReferenceEquals(BuildingIsland(attempt.Tag), attempt)) return false;
        Join(attempt);
        System.Exception? fault = FaultOf(attempt, work, out bool refused) ?? unpublished;
        if (fault != null && work != null) Failed(work, attempt.Tag, fault);
        bool resumes = (attempt.KeepCheckpoints || attempt.WentBack) && fault == null && !refused
            && !s_unforgotten.Contains(attempt.Tag) && work?.Later.Contains(attempt.Tag - 1) != false;
        if (resumes) CheckpointWriter.KeepForResume(attempt.Tag, attempt.Generation);
        else
            try { CheckpointWriter.Forget(attempt.Tag, attempt.Generation); }
            catch (System.Exception error) when (error is System.IO.IOException or System.UnauthorizedAccessException) { Unforgotten(attempt.Tag, error); }
        if (CrossIslandReads.IsHidden(attempt.Tag) && !s_unforgotten.Contains(attempt.Tag)) WaitsToBeForgotten(attempt.Tag, attempt.OnLand, folded: false);
        return resumes;
    }

    /// <summary>
    /// The seam before a zone is read for the game (its spawn, ghost or live, before vanilla's placement reads it): a
    /// zone this spawn generates while a queue holds its session is recorded as explored (<see cref="s_explored"/>). Where it is
    /// in the reach of an island being built, what is planned from now on goes round it (NetworkCutoff.PlanStaged): a road being
    /// planned meanwhile is judged against it before it is stored (RoadNetworkGenerator.RoadRefusal, <see cref="Stores"/>), so the island goes on. Only an
    /// island that has a road there already goes back (<see cref="GoesBack"/>). The game is never held: what an island being
    /// built has stored is in no read of it (CrossIslandReads). Nothing where no queue holds one.
    /// </summary>
    internal static void BeforeZoneRead(Vector2s zone)
    {
        bool generates = !ZoneSystem.instance.IsZoneGenerated(zone);
        bool explores = (Holds || s_kept != null || s_unread) && generates;
        if (explores) s_explored.Add(zone);
        // Only a zone generated now changes what the island must plan round; one generated already is read as the published
        // network leaves it (the island hidden) and owed the island at its publish (the bake's append branch).
        if (!generates) return;
        if (s_held is RoadNetworkGenerator.GenerationWork work)
            foreach (var back in s_wentBack)
                if (ReachOf(work, back.Key).Contains(zone)) back.Value.Restart();
        bool planned = false;
        foreach (Attempt attempt in Building)
        {
            if (!attempt.Affects(zone)) continue;
            // Planned round before the attempt's roads are asked, as Stores adds a road's zones before it asks what is planned
            // round: whichever is first, one of the two sees the other.
            if (!planned) { NetworkCutoff.PlanStaged(s_explored); planned = true; }
            if (attempt.RunsThrough(zone)) GoesBack(attempt);
        }
    }

    /// <summary>
    /// A road about to be stored on this thread, <paramref name="zones"/> every zone it writes: on an island being built in the
    /// background they are its own from here on (<see cref="Attempt.RunsThrough(Vector2s)"/>, its next checkpoint's), and where one of them was
    /// explored since the road was judged, the island goes back instead (<see cref="GoesBack"/>, thrown as its stop). Nothing elsewhere.
    /// </summary>
    internal static void Stores(System.Func<IEnumerable<Vector2s>> zones)
    {
        int me = CrossIslandReads.Me;
        if (me != 0 && BuildingIsland(me) is Attempt attempt) Stores(attempt, zones());
    }

    private static void Stores(Attempt attempt, IEnumerable<Vector2s> zones)
    {
        attempt.RunsThrough(zones);
        if (!zones.Any(NetworkCutoff.Avoids)) return;
        GoesBack(attempt);
        attempt.Stop.Token.ThrowIfCancellationRequested();
    }

    /// <summary><paramref name="attempt"/> told to stop because a road of its island runs through land explored since, its checkpoints
    /// kept: once its work has ended (<see cref="Finish"/>) and no new land of it was explored for a while
    /// (<see cref="SettlesAfter"/>), the island goes on from its last checkpoint without a road there
    /// (CheckpointWriter.BuildsOn). Any thread.</summary>
    private static void GoesBack(Attempt attempt)
    {
        attempt.WentBack = true;
        attempt.Stop.Cancel();
    }
}
