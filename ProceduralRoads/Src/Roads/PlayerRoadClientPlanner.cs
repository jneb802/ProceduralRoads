using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Lifecycle state of the client-side Hoe Road Surveyor planner.</summary>
public enum ClientPlanState
{
    Idle = 0,
    RequestingSnapshot = 1,
    Planning = 2,
    Ready = 3,
    Refused = 4,
    Submitting = 5,
    Committed = 6,
}

/// <summary>
/// Client-side cancellable background road planner for the Hoe Road Surveyor (0% server CPU).
/// Runs a bounded extension A* search + <see cref="RoadNetworkGenerator.PlanSearchedPath"/> against the client's
/// local <see cref="WorldGenerator.instance"/>, synced <see cref="RoadSpatialGrid"/>, and cached anti-spoiler
/// <see cref="PlayerRoadSnapshot"/>. Automatically invalidates and re-plans when <see cref="RoadNetworkSync.NetworkChanged"/>
/// fires mid-preview.
/// The one owner of client-side player road planning (docs/OWNERS.md).
/// </summary>
public static partial class PlayerRoadClientPlanner
{
    /// <summary>Minimum distance (metres) from the last pinned checkpoint before appending a live tether tail.</summary>
    public const float LiveTailMinDistance = MinPinSpacingMeters;

    /// <summary>Movement threshold (metres) that triggers a debounced live-tether refresh.</summary>
    public const float LiveReplanMoveThreshold = 5f;

    /// <summary>Movement threshold (metres) that interrupts an in-flight live search early.</summary>
    public const float LiveInterruptMoveThreshold = 18f;

    /// <summary>Minimum interval (seconds) between consecutive live-tether refreshes.</summary>
    public const float LiveReplanMinIntervalSeconds = 0.30f;

    /// <summary>Minimum distance (metres) between consecutive stakes: closer, the planner has no room to shape the road between them.</summary>
    public const float MinPinSpacingMeters = 8f;

    /// <summary>Maximum time (seconds) to wait for a server commit response before unlocking the surveyor.</summary>
    public const float CommitTimeoutSeconds = 30f;

    /// <summary>Confirmation window (seconds) for double-pressing [U] to undo the player's last built road.</summary>
    public const float UndoLastConfirmWindowSeconds = 5f;

    private static readonly List<Vector2> s_marks = new();
    private static List<Vector2> s_lastPlannedMarks = new();
    private static PlayerRoadMode s_mode = PlayerRoadMode.AutoConnectToRoad;
    private static PlayerRoadSnapshot? s_snapshot;
    private static bool s_snapshotInFlight;
    private static float s_snapshotRequestTime;
    private static ClientPlanState s_state = ClientPlanState.Idle;
    private static string s_statusBanner = string.Empty;

    private static Vector2? s_liveTarget;
    private static Vector2? s_lastPlannedLiveTarget;
    private static float s_lastLivePlanTime;
    private static Vector2? s_committedAt;
    private static bool s_hasLiveTail;
    private static float s_pinnedLengthMeters;
    private static bool s_isLiveRefresh;
    /// <summary>The refusal shown stands while the planner tries other ways round it (<see cref="Tick"/>).</summary>
    private static bool s_lookingForAWayRound;
    /// <summary>Where the player aimed as that refusal came (null: at the last stake).</summary>
    private static Vector2? s_lookedFrom;
    /// <summary><see cref="LearnedRevision"/> as the running plan started.</summary>
    private static int s_learnedAtPlanStart;

    private static CancellationTokenSource? s_cancel;
    private static Task<ClientPlanOutcome>? s_worker;
    private static int s_plannedNetworkVersion;
    private static bool s_subscribedNetworkChange;
    private static bool s_confirmOwnZonesArmed;
    private static bool s_waitingForLocalRollout;
    private static string s_pendingCommitDoneMessage = string.Empty;
    private static float s_commitStartedAt;
    private static long s_lastBuiltUnixUtc;
    private static float s_undoLastArmedUntil;
    private static bool s_undoLastInFlight;

    /// <summary>True while a committed road is verifying, rolling out terrain/structures, or undoing (all survey commands locked).</summary>
    public static bool IsLocked => s_state == ClientPlanState.Submitting || s_waitingForLocalRollout || s_undoLastInFlight;

    /// <summary>True while the double-press confirmation window for undoing the player's last built road is armed.</summary>
    public static bool IsSelfUndoArmed => s_undoLastArmedUntil > Time.unscaledTime;

    /// <summary>True after the server warned that the current route passes near this player's own structures, awaiting a second confirmation.</summary>
    public static bool IsConfirmOwnZonesArmed => s_confirmOwnZonesArmed;

    /// <summary>Records that the local player just built a road (commit or funded yard completion) for the self-undo grace window.</summary>
    internal static void NotifyRoadBuilt(long? nowUnixUtc = null)
    {
        s_lastBuiltUnixUtc = nowUnixUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        s_undoLastArmedUntil = 0f;
    }

    /// <summary>Clears local self-undo tracking (on world unload or after self-undo completes).</summary>
    internal static void ClearLastBuilt()
    {
        s_lastBuiltUnixUtc = 0L;
        s_undoLastArmedUntil = 0f;
        s_undoLastInFlight = false;
    }

    /// <summary>
    /// Returns remaining seconds in the player self-undo grace window for the local player's most recently built road
    /// (or sets <paramref name="unlimited"/> when <c>PlayerUndoWindowSeconds == 0</c>).
    /// </summary>
    public static int GetSelfUndoRemainingSeconds(PlayerRoadSettings settings, out bool unlimited) =>
        GetSelfUndoRemainingSeconds(settings, out unlimited, nowUnixUtc: null);

    internal static int GetSelfUndoRemainingSeconds(PlayerRoadSettings settings, out bool unlimited, long? nowUnixUtc)
    {
        unlimited = false;
        if (s_lastBuiltUnixUtc <= 0L) return 0;
        PlayerRoadSettings clean = settings.Sanitized();
        if (!clean.Enabled || clean.PlayerUndoWindowSeconds < 0) return 0;
        if (clean.PlayerUndoWindowSeconds == 0)
        {
            unlimited = true;
            return 0;
        }
        long now = nowUnixUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long elapsed = Math.Max(0L, now - s_lastBuiltUnixUtc);
        long remaining = clean.PlayerUndoWindowSeconds - elapsed;
        return remaining > 0L ? (int)Math.Min(int.MaxValue, remaining) : 0;
    }

    /// <summary>
    /// Handles context-sensitive [U] when no checkpoints are pinned: first press arms a 5-second confirmation window;
    /// second press within that window sends the server-authoritative self-undo request.
    /// </summary>
    internal static bool TryTriggerSelfUndo(PlayerRoadSettings settings, out string centerMessage)
    {
        centerMessage = string.Empty;
        if (IsLocked) return false;
        int remaining = GetSelfUndoRemainingSeconds(settings, out bool unlimited);
        if (!unlimited && remaining <= 0)
        {
            s_undoLastArmedUntil = 0f;
            return false;
        }

        if (Time.unscaledTime > s_undoLastArmedUntil)
        {
            s_undoLastArmedUntil = Time.unscaledTime + UndoLastConfirmWindowSeconds;
            string undoKey = HoeRoadSurveyor.ClearPromptLabel();
            centerMessage = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Press [{0}] again within {1:F0} s to tear up the last road you built.",
                undoKey, UndoLastConfirmWindowSeconds);
            return true;
        }

        s_undoLastArmedUntil = 0f;
        s_undoLastInFlight = true;
        s_statusBanner = "Tearing up your last road...";
        centerMessage = s_statusBanner;

        PlayerRoadSync.RequestPlayerUndoLast((ok, msg) =>
        {
            s_undoLastInFlight = false;
            if (ok)
            {
                ClearLastBuilt();
                ForgetLearned();
                s_snapshot = null;
                s_snapshotInFlight = false;
                s_committedAt = null;
                s_state = ClientPlanState.Idle;
            }
            else if (msg.IndexOf("expired", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("disabled", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("No recent road", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ClearLastBuilt();
            }
            s_statusBanner = msg;
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(msg));
        });
        return true;
    }

    /// <summary>Wraps a Valheim <see cref="MessageHud.MessageType.Center"/> banner into short lines so it never clips off-screen.</summary>
    internal static string WrapCenterMessage(string? text, int maxLine = 46)
    {
        if (string.IsNullOrWhiteSpace(text) || text!.Length <= maxLine)
            return text ?? string.Empty;

        var sb = new System.Text.StringBuilder(text.Length + 8);
        string[] paragraphs = text.Split('\n');
        for (int p = 0; p < paragraphs.Length; p++)
        {
            if (p > 0) sb.Append('\n');
            string para = paragraphs[p].Trim();
            if (para.Length <= maxLine)
            {
                sb.Append(para);
                continue;
            }
            string[] words = para.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int lineLen = 0;
            for (int w = 0; w < words.Length; w++)
            {
                string word = words[w];
                if (lineLen > 0 && lineLen + 1 + word.Length > maxLine)
                {
                    sb.Append('\n');
                    lineLen = 0;
                }
                if (lineLen > 0) { sb.Append(' '); lineLen++; }
                sb.Append(word);
                lineLen += word.Length;
            }
        }
        return sb.ToString();
    }

    /// <summary>Live human-readable progress string while verifying, rolling out, or undoing a committed road.</summary>
    public static string BuildProgressStatus()
    {
        if (s_undoLastInFlight)
            return "Tearing up your last road...";
        if (s_waitingForLocalRollout || PlayerRoadSync.IsApplyingLocalRoad)
        {
            var (applied, total) = PlayerRoadSync.LocalRolloutProgress;
            if (total > 0 && applied < total)
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(100f * applied / total), 0, 100);
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Laying the road... {0}%", pct);
            }
            var (piecesDone, piecesTotal, drainingStructures) = PlayerRoadSync.LocalStructureRolloutProgress;
            if (drainingStructures && piecesTotal > 0)
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(100f * piecesDone / piecesTotal), 0, 100);
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Raising bridges and stairs... {0}%", pct);
            }
            return "Laying the road...";
        }
        float elapsed = Mathf.Max(0f, Time.unscaledTime - s_commitStartedAt);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            s_pendingYardPosition.HasValue
                ? "Raising the Construction Yard... ({0:F0} s)"
                : "Measuring the ground... ({0:F0} s)",
            elapsed);
    }

    private static List<PreviewDot> s_dots = new();
    private static List<Vector2> s_coarsePath = new();
    private static PlayerRoadCostBreakdown? s_cost;
    private static RoadExtensionRefusal? s_refusal;
    private static float s_lengthMeters;
    private static int s_bridgeCount;
    private static int s_stairCount;
    private static bool s_tetherPaused;
    private static bool s_placingYard;
    private static Vector2? s_pendingYardPosition;
    private static bool? s_lastFreeBuildState;

    public static bool IsTetherPaused => s_tetherPaused;

    /// <summary>Whether the player is currently moving and aiming a Construction Yard ghost before clicking [LMB] to place it.</summary>
    public static bool IsPlacingYard => s_placingYard && s_state == ClientPlanState.Ready && s_coarsePath.Count >= 2;

    /// <summary>Locked yard placement position kept visible as a pulsing gold ghost while the server verifies &amp; spawns the Construction Yard.</summary>
    public static Vector2? PendingYardPosition => s_state == ClientPlanState.Submitting ? s_pendingYardPosition : null;

    /// <summary>Builds the deterministic yard layout matching the currently ready road's material bill (or null when no route is ready).</summary>
    public static PlayerRoadYardPlan? ActiveYardPlan
    {
        get
        {
            if (s_state != ClientPlanState.Ready || s_cost == null) return null;
            var req = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < s_cost.Items.Count; i++)
                if (s_cost.Items[i].Count > 0)
                    req[s_cost.Items[i].PrefabName] = s_cost.Items[i].Count;
            return PlayerRoadYardLayout.Compute(req, null);
        }
    }

    /// <summary>Enters or exits Construction Yard placement ghost mode.</summary>
    public static void SetPlacingYard(bool placing)
    {
        s_placingYard = placing && s_state == ClientPlanState.Ready && s_coarsePath.Count >= 2;
    }

    /// <summary>Evaluates whether <paramref name="worldPos"/> is a valid location for the currently ready road's Construction Yard.</summary>
    public static bool EvaluateYardPlacement(Vector2 worldPos, out PlayerRoadYardPlan? plan, out float edgeDistanceMeters, out string reason)
    {
        plan = ActiveYardPlan;
        edgeDistanceMeters = float.PositiveInfinity;
        if (plan == null || s_coarsePath.Count < 2)
        {
            reason = "No route is ready to build yet.";
            return false;
        }
        WorldGenerator? world = WorldGenerator.instance;
        bool onLand = world == null || RoadWater.Walked(world, worldPos);
        bool slopeOk = world == null || PlayerRoadPolicy.IsYardGroundSlopeAcceptable(worldPos, plan.Radius, world, out _);
        bool valid = PlayerRoadPolicy.IsValidYardPlacement(worldPos, s_coarsePath, world, out float centerDist, plan.Radius);
        edgeDistanceMeters = Mathf.Max(0f, centerDist - plan.Radius);
        if (!onLand)
        {
            reason = "The Construction Yard needs dry land.";
            return false;
        }
        if (!slopeOk)
        {
            reason = "The ground is too steep for a Construction Yard. Find flatter ground.";
            return false;
        }
        if (!valid)
        {
            reason = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Too far from the route ({0:F0} m). Stay within {1:F0} m of it.",
                edgeDistanceMeters, PlayerRoadPolicy.MaxYardDistanceFromRoad);
            return false;
        }
        PlayerRoadSettings settings = (s_snapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized();
        float groundY = world != null ? RoadNetworkGenerator.GroundBeforeRoads(worldPos.x, worldPos.y, world) : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.position.y : 0f);
        if (!HoeRoadSurveyor.HasRequiredCraftingStationAt(new Vector3(worldPos.x, groundY, worldPos.y), Player.m_localPlayer, settings))
        {
            reason = RoadExtensionMessages.CraftingStationRequired().Message;
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static ClientPlanState State => s_state;
    public static PlayerRoadMode Mode => s_mode;
    public static IReadOnlyList<Vector2> Marks => s_marks;
    public static IReadOnlyList<PreviewDot> PreviewDots => s_dots;
    public static IReadOnlyList<Vector2> CoarsePath => s_coarsePath;
    public static PlayerRoadSnapshot? CachedSnapshot => s_snapshot;
    public static PlayerRoadCostBreakdown? Cost => s_cost;
    public static RoadExtensionRefusal? Refusal => s_refusal;
    public static float LengthMeters => s_lengthMeters;
    public static float PinnedLengthMeters => s_pinnedLengthMeters;
    public static bool HasLiveTail => s_hasLiveTail;
    public static bool IsRefreshingLive => s_isLiveRefresh && s_worker != null && !s_worker.IsCompleted;
    /// <summary>Whether <paramref name="point"/> is too close to the last stake to place the next one there.</summary>
    public static bool TooCloseToLastStake(Vector2 point) =>
        s_marks.Count > 0 && Vector2.Distance(s_marks[s_marks.Count - 1], point) < MinPinSpacingMeters;
    public static int BridgeCount => s_bridgeCount;
    public static int StairCount => s_stairCount;
    public static string StatusBanner => s_statusBanner;
    public static int StepsSoFar => s_activeFinder?.StepsSoFar ?? 0;
    public static int StepBudget => ClientSearchBudget;
    public static bool HasActivePlan => s_marks.Count > 0 || s_dots.Count > 0 || s_state != ClientPlanState.Idle;

    internal static void EnsureSubscribed()
    {
        if (s_subscribedNetworkChange) return;
        s_subscribedNetworkChange = true;
        RoadNetworkSync.NetworkChanged += OnNetworkChanged;
    }

    private static void OnNetworkChanged(int newVersion)
    {
        ForgetLearned();
        bool hasFrozenTrail = s_tetherPaused && s_marks.Count == 0 && s_lastPlannedMarks.Count > 0;
        if (s_marks.Count == 0 && !s_hasLiveTail && !hasFrozenTrail) return;
        if (s_state == ClientPlanState.Idle || s_state == ClientPlanState.Committed || IsLocked) return;
        if (newVersion == s_plannedNetworkVersion) return;

        // Silently refresh snapshot & planned network version in the background (distant staged islands publishing
        // bump RoadNetworkVersion even when nothing changed near the player) without flashing a fake conflict error.
        CancelWorker();
        s_snapshot = null;
        s_snapshotInFlight = false;
        s_lastPlannedLiveTarget = null;
        s_refusal = null;
        TriggerPlan(includeLiveTail: s_liveTarget.HasValue && HoeRoadSurveyor.IsSurveyModeActive, keepExistingPreview: s_dots.Count > 0);
    }

    /// <summary>
    /// Live-tether tick called each frame from <see cref="HoeRoadSurveyor.Tick"/>:
    /// automatically trails a glowing route from the nearest existing road (or last pinned checkpoint) to the player's
    /// live aim/standing point as they walk or fly, debounced on the background thread without flickering existing dots.
    /// </summary>
    internal static void UpdateLiveTarget(Vector2? target, bool surveyorActive)
    {
        if (!surveyorActive)
        {
            if (s_marks.Count == 0 && !(s_tetherPaused && s_dots.Count > 0))
            {
                ClearLiveOnly();
            }
            else if (!s_tetherPaused && (s_hasLiveTail || s_liveTarget.HasValue))
            {
                // Freeze preview onto pinned checkpoints when the player puts the Hoe away to inspect their route.
                s_liveTarget = null;
                s_lastPlannedLiveTarget = null;
                if (s_state != ClientPlanState.Submitting && s_state != ClientPlanState.Committed)
                    TriggerPlan(includeLiveTail: false, keepExistingPreview: s_dots.Count > 0);
            }
            return;
        }

        EnsureSubscribed();
        if (IsLocked) return;
        if (s_tetherPaused) return;
        if (!target.HasValue) return;

        Vector2 pt = target.Value;
        if (!RoadConstants.InWorld(pt)) return;

        if (s_state == ClientPlanState.Committed)
        {
            if (s_committedAt.HasValue && Vector2.Distance(pt, s_committedAt.Value) < LiveTailMinDistance)
                return;
            s_state = ClientPlanState.Idle;
            s_committedAt = null;
            s_lastPlannedLiveTarget = null;
        }

        PlayerRoadSettings settings = (s_snapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized();
        if (!settings.Enabled) return;

        // While walking/flying over water or low shoreline below the roadbed flood floor, stay calm instead of flashing errors.
        if (WorldGenerator.instance != null && !RoadWater.Walked(WorldGenerator.instance, pt))
        {
            if (s_marks.Count == 0 && (s_worker == null || s_worker.IsCompleted))
            {
                s_dots.Clear();
                s_coarsePath.Clear();
                s_lastPlannedMarks.Clear();
                s_cost = null;
                s_refusal = null;
                s_hasLiveTail = false;
                s_lastPlannedLiveTarget = null;
                s_state = ClientPlanState.Idle;
                float g = RoadWater.Ground(WorldGenerator.instance, pt);
                s_statusBanner = g >= RoadWater.ShallowLine
                    ? "This is a river's course. Move away from the river."
                    : g > RoadWater.Surface
                    ? "Too close to the water. Step onto higher ground."
                    : "No road runs on water. Step onto dry land.";
            }
            return;
        }

        s_liveTarget = pt;

        // 0 pins + standing directly on an existing road: wait quietly for the player to walk outward or pin a start.
        if (s_marks.Count == 0 && RoadSpatialGrid.TryGetRoadHeightWithin(pt, PlayerRoadPolicy.AnchorSnapRadius, out _))
        {
            CancelWorker();
            s_isLiveRefresh = false;
            s_dots.Clear();
            s_coarsePath.Clear();
            s_lastPlannedMarks.Clear();
            s_cost = null;
            s_refusal = null;
            s_hasLiveTail = false;
            s_pinnedLengthMeters = 0f;
            s_lastPlannedLiveTarget = null;
            s_state = ClientPlanState.Idle;
            s_statusBanner = $"You stand on a road. Walk away from it to scout a new one, or press [{HoeRoadSurveyor.PinPromptLabel()}] to start here.";
            PrewarmSnapshot(pt);
            return;
        }

        // 1 pin on a road, player hasn't walked far enough away from it yet.
        if (s_marks.Count == 1
            && s_mode == PlayerRoadMode.OutwardFromRoad
            && Vector2.Distance(s_marks[0], pt) < LiveTailMinDistance)
        {
            if (s_lastPlannedLiveTarget.HasValue || s_hasLiveTail)
            {
                CancelWorker();
                s_isLiveRefresh = false;
                s_dots.Clear();
                s_coarsePath.Clear();
                s_lastPlannedMarks.Clear();
                s_cost = null;
                s_refusal = null;
                s_hasLiveTail = false;
                s_lastPlannedLiveTarget = null;
                s_state = ClientPlanState.Idle;
            }
            s_statusBanner = "The new road starts here. Walk on to scout its path.";
            return;
        }

        // Standing right on top of the last pinned checkpoint (or at max checkpoints): snap cleanly to pinned route.
        bool canAppendLiveTail = s_marks.Count == 0
            || (s_marks.Count < settings.MaxGuideMarks && Vector2.Distance(s_marks[s_marks.Count - 1], pt) >= LiveTailMinDistance);
        if (!canAppendLiveTail)
        {
            if (s_hasLiveTail && (s_worker == null || s_worker.IsCompleted))
            {
                s_lastPlannedLiveTarget = null;
                TriggerPlan(includeLiveTail: false, keepExistingPreview: s_dots.Count > 0);
            }
            return;
        }

        // Debounced live refresh: re-plan when player moves >= 5 m, or interrupt early if sprinting/flying >= 18 m ahead.
        float moved = s_lastPlannedLiveTarget.HasValue
            ? Vector2.Distance(pt, s_lastPlannedLiveTarget.Value)
            : float.MaxValue;
        bool workerRunning = s_worker != null && !s_worker.IsCompleted;
        bool timeReady = !s_lastPlannedLiveTarget.HasValue || (Time.unscaledTime - s_lastLivePlanTime >= LiveReplanMinIntervalSeconds);

        if (!workerRunning && moved >= LiveReplanMoveThreshold && timeReady)
        {
            s_lastPlannedLiveTarget = pt;
            s_lastLivePlanTime = Time.unscaledTime;
            TriggerPlan(includeLiveTail: true, keepExistingPreview: s_dots.Count > 0);
        }
        else if (workerRunning && moved >= LiveInterruptMoveThreshold)
        {
            s_lastPlannedLiveTarget = pt;
            s_lastLivePlanTime = Time.unscaledTime;
            TriggerPlan(includeLiveTail: true, keepExistingPreview: s_dots.Count > 0);
        }
    }

    private static void ClearLiveOnly()
    {
        if (s_marks.Count > 0) return;
        CancelWorker();
        s_liveTarget = null;
        s_lastPlannedLiveTarget = null;
        s_isLiveRefresh = false;
        s_hasLiveTail = false;
        s_pinnedLengthMeters = 0f;
        s_dots.Clear();
        s_coarsePath.Clear();
        s_lastPlannedMarks.Clear();
        s_cost = null;
        s_refusal = null;
        s_lengthMeters = 0f;
        s_bridgeCount = 0;
        s_stairCount = 0;
        s_statusBanner = string.Empty;
        s_confirmOwnZonesArmed = false;
        s_waitingForLocalRollout = false;
        s_pendingCommitDoneMessage = string.Empty;
        s_state = ClientPlanState.Idle;
    }

    /// <summary>Why no stake can be placed at <paramref name="point"/> now, or null where one can: what the stake shown at the
    /// player's aim is red for, and what a click there says. A stake goes on a road, where the new one starts, or at the end of the
    /// route shown, once one is found to where the player aims.</summary>
    internal static string? WhyNoStakeAt(Vector2 point, out bool onRoad)
    {
        onRoad = false;
        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled) return RoadExtensionMessages.Disabled().Message;
        if (s_tetherPaused) return $"Press [{HoeRoadSurveyor.TetherPromptLabel()}] to place more survey stakes.";
        if (s_marks.Count >= settings.MaxGuideMarks) return RoadExtensionMessages.TooManyGuideMarks(settings.MaxGuideMarks).Message;
        if (!RoadConstants.InWorld(point)) return RoadExtensionMessages.OutOfWorld().Message;
        if (WorldGenerator.instance != null && !RoadWater.Walked(WorldGenerator.instance, point))
            return RoadExtensionMessages.NotWalked(WorldGenerator.instance, point, point).Message;
        if (TooCloseToLastStake(point)) return RoadExtensionMessages.StakesTooClose(MinPinSpacingMeters);
        onRoad = s_marks.Count == 0 && RoadSpatialGrid.TryGetRoadHeightWithin(point, PlayerRoadPolicy.AnchorSnapRadius, out _);
        if (onRoad) return null;
        if (s_state == ClientPlanState.Ready && s_hasLiveTail && s_lastPlannedMarks.Count == s_marks.Count + 1
            && Vector2.Distance(s_lastPlannedMarks[s_marks.Count], point) <= LiveReplanMoveThreshold)
            return null;
        if (s_state == ClientPlanState.Refused && !IsRefreshingLive) return "The way to here is barred.";
        return "Still scouting a path. Wait a moment before placing the stake.";
    }

    /// <summary>Places a stake at <paramref name="worldPoint"/>, at the end of the route shown (<see cref="WhyNoStakeAt"/>), and
    /// keeps that route.</summary>
    public static bool AddMark(Vector2 worldPoint, out string? immediateFeedback)
    {
        EnsureSubscribed();
        immediateFeedback = WhyNoStakeAt(worldPoint, out bool startingOnRoad);
        if (immediateFeedback != null) return false;
        // The route shown is planned to where the player aimed a step or two ago: the stake goes at its end, and keeps it.
        if (!startingOnRoad) worldPoint = s_lastPlannedMarks[s_lastPlannedMarks.Count - 1];

        if (s_marks.Count == 0)
        {
            bool nearRoad = RoadSpatialGrid.TryGetRoadHeightWithin(worldPoint, PlayerRoadPolicy.AnchorSnapRadius, out _);
            s_mode = nearRoad ? PlayerRoadMode.OutwardFromRoad : PlayerRoadMode.AutoConnectToRoad;
        }

        s_marks.Add(worldPoint);
        PlayerRoadSavedRoutes.Add(startingOnRoad ? null : s_coarsePath);
        s_committedAt = null;
        s_confirmOwnZonesArmed = false;
        s_undoLastArmedUntil = 0f;
        s_lastPlannedLiveTarget = null;
        s_statusBanner = string.Empty;
        TriggerPlan(includeLiveTail: false, keepExistingPreview: s_dots.Count > 0);
        return true;
    }

    /// <summary>Removes the last pinned checkpoint and resumes live tethering from the previous checkpoint (or nearest road).</summary>
    public static bool UndoMark()
    {
        if (s_marks.Count == 0) return false;
        s_marks.RemoveAt(s_marks.Count - 1);
        PlayerRoadSavedRoutes.RemoveLast();
        s_confirmOwnZonesArmed = false;
        s_lastPlannedLiveTarget = null;
        if (s_marks.Count == 0)
        {
            Clear();
            return true;
        }
        bool appendLive = !s_tetherPaused
            && s_liveTarget.HasValue
            && HoeRoadSurveyor.IsSurveyModeActive
            && Vector2.Distance(s_marks[s_marks.Count - 1], s_liveTarget.Value) >= LiveTailMinDistance;
        TriggerPlan(includeLiveTail: appendLive, keepExistingPreview: false);
        return true;
    }

    /// <summary>
    /// Toggles live tethering on/off. When paused, freezes the currently pinned (or ready live) route so the
    /// player can fly around and inspect the preview dots without the tether following them, then build ([G]).
    /// Returns true if tether is now paused (OFF).
    /// </summary>
    public static bool ToggleTether()
    {
        if (IsLocked) return s_tetherPaused;
        s_tetherPaused = !s_tetherPaused;
        if (s_tetherPaused)
        {
            s_liveTarget = null;
            s_lastPlannedLiveTarget = null;
            // A plan still running to where the player aimed is dropped too: its refusal is not the staked road's.
            if (s_marks.Count > 0 && (s_hasLiveTail || s_worker != null) && s_state != ClientPlanState.Submitting && s_state != ClientPlanState.Committed)
            {
                TriggerPlan(includeLiveTail: false, keepExistingPreview: s_dots.Count > 0);
            }
            else if (s_marks.Count == 0 && s_state == ClientPlanState.Ready && s_lastPlannedMarks.Count > 0)
            {
                // Keep the ready live route frozen as-is for inspection & [G] build.
                CancelWorker();
                s_isLiveRefresh = false;
                s_hasLiveTail = false;
            }
            else if (s_marks.Count == 0 && s_dots.Count == 0)
            {
                CancelWorker();
                s_isLiveRefresh = false;
                s_statusBanner = $"Press [{HoeRoadSurveyor.TetherPromptLabel()}] to place more survey stakes.";
            }
        }
        else
        {
            s_lastPlannedLiveTarget = null;
            if (s_marks.Count == 0 && s_dots.Count == 0)
                s_statusBanner = string.Empty;
        }
        return s_tetherPaused;
    }

    /// <summary>Cancels any running search and clears all pinned checkpoints, preview dots, and state.</summary>
    public static void Clear()
    {
        CancelWorker();
        ForgetLearned();
        s_marks.Clear();
        PlayerRoadSavedRoutes.Clear();
        s_lookingForAWayRound = false;
        s_lastPlannedMarks.Clear();
        s_dots.Clear();
        s_coarsePath.Clear();
        s_cost = null;
        s_refusal = null;
        s_lengthMeters = 0f;
        s_pinnedLengthMeters = 0f;
        s_hasLiveTail = false;
        s_isLiveRefresh = false;
        s_tetherPaused = false;
        s_placingYard = false;
        s_pendingYardPosition = null;
        PlayerRoadConstructionYardComponent.ClearLocalVerifyingYard();
        s_lastPlannedLiveTarget = null;
        s_committedAt = null;
        s_bridgeCount = 0;
        s_stairCount = 0;
        s_statusBanner = string.Empty;
        s_confirmOwnZonesArmed = false;
        s_undoLastArmedUntil = 0f;
        s_waitingForLocalRollout = false;
        s_pendingCommitDoneMessage = string.Empty;
        s_state = ClientPlanState.Idle;
    }

    /// <summary>Resets all planner and snapshot caches on world unload.</summary>
    internal static void Reset()
    {
        Clear();
        ClearLastBuilt();
        s_liveTarget = null;
        s_snapshot = null;
        s_snapshotInFlight = false;
    }

    /// <summary>Submits the currently ready preview (pinned checkpoints + optional live tail) to the server, placing any Construction Yard at <paramref name="yardWorldPos"/>.</summary>
    public static bool ConfirmCommit(bool useConstructionYard, Vector2? yardWorldPos, out string feedback)
    {
        List<Vector2> commitMarks = s_lastPlannedMarks.Count > 0 ? s_lastPlannedMarks : s_marks;
        if (s_state != ClientPlanState.Ready || s_coarsePath.Count < 2 || commitMarks.Count == 0)
        {
            feedback = s_refusal?.Message ?? "No route is ready to build yet.";
            return false;
        }
        PlayerRoadSettings settings = (s_snapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized();
        if (!settings.Enabled)
        {
            feedback = RoadExtensionMessages.Disabled().Message;
            return false;
        }
        if (useConstructionYard && yardWorldPos.HasValue)
        {
            if (!EvaluateYardPlacement(yardWorldPos.Value, out _, out _, out feedback)) return false;
        }
        s_placingYard = false;
        Vector2 placePos = yardWorldPos ?? commitMarks[0];
        s_pendingYardPosition = useConstructionYard ? placePos : null;
        if (useConstructionYard)
        {
            float placeYaw = PlayerRoadYardLayout.ComputeYawTowardRoad(placePos, s_coarsePath);
            PlayerRoadConstructionYardComponent.SpawnLocalVerifyingYard(placePos, placeYaw, ActiveYardPlan, s_lengthMeters);
        }

        PlayerRoadMode commitMode = s_marks.Count == 0 ? PlayerRoadMode.AutoConnectToRoad : s_mode;
        Vector2 committedTip = commitMarks[commitMarks.Count - 1];
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = PlayerRoadSync.LocalPlayerId(),
            PeerId = ZNet.instance != null ? ZNet.GetUID() : 0L,
            NetworkVersion = s_plannedNetworkVersion,
            Mode = commitMode,
            AnchorPoint = commitMarks[0],
            GuideMarks = new List<Vector2>(commitMarks),
            CoarsePath = new List<Vector2>(s_coarsePath),
            UseConstructionYard = useConstructionYard,
            ConfirmOwnZones = s_confirmOwnZonesArmed,
            YardPosition = useConstructionYard ? yardWorldPos : null,
        };

        CancelWorker();
        s_isLiveRefresh = false;
        s_commitStartedAt = Time.unscaledTime;
        s_state = ClientPlanState.Submitting;
        s_statusBanner = useConstructionYard ? "Raising the Construction Yard..." : "Laying the road...";
        feedback = s_statusBanner;

        PlayerRoadSync.SubmitCommit(req, resp =>
        {
            s_pendingYardPosition = null;
            PlayerRoadConstructionYardComponent.ClearLocalVerifyingYard();
            if (resp.Accepted)
            {
                ForgetLearned();
                s_committedAt = committedTip;
                s_statusBanner = resp.Message;
                s_refusal = null;
                s_marks.Clear();
                PlayerRoadSavedRoutes.Clear();
                s_lastPlannedMarks.Clear();
                s_coarsePath.Clear();
                s_hasLiveTail = false;
                s_pinnedLengthMeters = 0f;
                s_lastPlannedLiveTarget = null;
                s_confirmOwnZonesArmed = false;
                s_tetherPaused = false;
                if (!resp.ConstructionYardPlaced)
                    NotifyRoadBuilt();
                if (!resp.ConstructionYardPlaced && PlayerRoadSync.IsApplyingLocalRoad)
                {
                    // Keep committed gold dots visible and inputs locked until staggered terrain rollout finishes.
                    s_waitingForLocalRollout = true;
                    s_pendingCommitDoneMessage = resp.Message;
                    s_state = ClientPlanState.Submitting;
                }
                else
                {
                    s_waitingForLocalRollout = false;
                    s_state = ClientPlanState.Committed;
                    s_dots.Clear();
                    Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(resp.Message));
                }
            }
            else
            {
                s_refusal = new RoadExtensionRefusal(resp.RefusalCode, resp.Message, resp.RefusalPoint);
                s_statusBanner = resp.Message;
                s_lastPlannedLiveTarget = s_liveTarget;
                if (resp.RefusalCode == RoadExtensionRefusalCode.OwnBuildConfirmation)
                {
                    s_confirmOwnZonesArmed = true;
                    s_state = ClientPlanState.Ready;
                }
                else if (resp.RefusalCode == RoadExtensionRefusalCode.NetworkChanged)
                {
                    s_snapshot = null;
                    s_snapshotInFlight = false;
                    s_refusal = null;
                    s_state = ClientPlanState.RequestingSnapshot;
                    TriggerPlan(includeLiveTail: s_liveTarget.HasValue && HoeRoadSurveyor.IsSurveyModeActive, keepExistingPreview: s_dots.Count > 0);
                }
                else
                {
                    s_state = ClientPlanState.Refused;
                }
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(resp.Message));
            }
        });
        return true;
    }

    /// <summary>Called once per frame from <see cref="ProceduralRoadsPlugin.Update"/> to harvest completed background plans.</summary>
    internal static void Tick()
    {
        if (s_undoLastArmedUntil > 0f && Time.unscaledTime >= s_undoLastArmedUntil)
            s_undoLastArmedUntil = 0f;

        if (s_state == ClientPlanState.Submitting && !s_waitingForLocalRollout
            && Time.unscaledTime - s_commitStartedAt >= CommitTimeoutSeconds)
        {
            s_pendingYardPosition = null;
            PlayerRoadConstructionYardComponent.ClearLocalVerifyingYard();
            s_state = ClientPlanState.Refused;
            s_refusal = RoadExtensionMessages.ServerBusy();
            s_statusBanner = "No answer from the server. Try again.";
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(s_statusBanner));
            return;
        }

        if (s_waitingForLocalRollout && !PlayerRoadSync.IsApplyingLocalRoad)
        {
            s_waitingForLocalRollout = false;
            s_state = ClientPlanState.Committed;
            s_dots.Clear();
            if (!string.IsNullOrEmpty(s_pendingCommitDoneMessage))
            {
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(s_pendingCommitDoneMessage));
                s_pendingCommitDoneMessage = string.Empty;
            }
        }

        // Re-evaluate cost, length limits, and Construction Yard requirement immediately when Free Build (nocost) is toggled
        // (and auto-heal any stale Free cost left over from a prior Free Build state or hot-reload).
        bool curFreeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        bool staleFreeCost = !curFreeBuild
            && s_cost != null && s_cost.IsFree
            && s_lengthMeters > 1f
            && (s_snapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized().CostMultiplier > 0f
            && s_worker == null;
        if ((s_lastFreeBuildState.HasValue && s_lastFreeBuildState.Value != curFreeBuild) || staleFreeCost)
        {
            s_lastFreeBuildState = curFreeBuild;
            if (!IsLocked && HasActivePlan && (s_marks.Count > 0 || s_dots.Count > 0))
            {
                if (curFreeBuild && s_placingYard) s_placingYard = false;
                s_lastPlannedLiveTarget = null;
                TriggerPlan(includeLiveTail: s_hasLiveTail && !s_tetherPaused, keepExistingPreview: s_dots.Count > 0);
            }
        }
        else
        {
            s_lastFreeBuildState = curFreeBuild;
        }

        if (s_worker == null || !s_worker.IsCompleted) return;
        Task<ClientPlanOutcome> done = s_worker;
        s_worker = null;
        s_activeFinder = null;
        s_isLiveRefresh = false;

        if (done.IsCanceled) return;
        if (s_marks.Count == 0 && !HoeRoadSurveyor.IsSurveyModeActive)
        {
            ClearLiveOnly();
            return;
        }
        if (done.IsFaulted)
        {
            Exception? baseEx = done.Exception?.GetBaseException();
            string msg = baseEx?.Message ?? "Planning error";
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadClientPlanner] Background plan faulted: {baseEx}");
            Vector2 refPt = s_marks.Count > 0 ? s_marks[0] : (s_liveTarget ?? Vector2.zero);
            s_refusal = RoadExtensionMessages.TranslatePlannerRefusal(msg, null, refPt);
            s_dots.Clear();
            s_state = ClientPlanState.Refused;
            s_lookingForAWayRound = false;
            return;
        }

        ClientPlanOutcome outcome = done.Result;
        if (outcome.NetworkVersion != RoadSpatialGrid.RoadNetworkVersion && (s_marks.Count > 0 || s_liveTarget.HasValue))
        {
            // Network moved while our client thread planned; re-request snapshot & re-plan.
            ForgetLearned();
            s_snapshot = null;
            s_snapshotInFlight = false;
            s_state = ClientPlanState.RequestingSnapshot;
            TriggerPlan(includeLiveTail: outcome.HasLiveTail && HoeRoadSurveyor.IsSurveyModeActive, keepExistingPreview: false);
            return;
        }

        s_plannedNetworkVersion = outcome.NetworkVersion;
        bool lookOn = !outcome.Success && LearnedRevision != s_learnedAtPlanStart;
        bool sameAim = s_lookedFrom.HasValue == outcome.HasLiveTail
            && (!s_lookedFrom.HasValue || Vector2.Distance(s_lookedFrom.Value, outcome.PlannedMarks[outcome.PlannedMarks.Count - 1]) < LiveReplanMoveThreshold);
        if (!outcome.Success && s_lookingForAWayRound && sameAim)
        {
            // Another way round failed too: the first refusal, of the most direct road, stays shown while the player aims there.
            LookOnOrGiveUp(lookOn, outcome.HasLiveTail);
            return;
        }
        s_dots = outcome.Dots;
        s_coarsePath = outcome.CoarsePath;
        s_lastPlannedMarks = outcome.PlannedMarks;
        s_cost = outcome.Cost;
        s_refusal = outcome.Refusal;
        s_lengthMeters = outcome.LengthMeters;
        s_pinnedLengthMeters = outcome.PinnedLengthMeters;
        s_hasLiveTail = outcome.HasLiveTail;
        s_bridgeCount = outcome.BridgeCount;
        s_stairCount = outcome.StairCount;
        s_state = outcome.Success ? ClientPlanState.Ready : ClientPlanState.Refused;
        s_statusBanner = outcome.Success
            ? $"The way is clear: {outcome.LengthMeters:F0} m"
            : (outcome.Refusal?.Message ?? "No road can go here.");
        if (!outcome.Success)
        {
            s_lookedFrom = outcome.HasLiveTail ? outcome.PlannedMarks[outcome.PlannedMarks.Count - 1] : null;
            LookOnOrGiveUp(lookOn, outcome.HasLiveTail);
        }
        else
        {
            s_lookingForAWayRound = false;
            if (!outcome.HasLiveTail) PlayerRoadSavedRoutes.Replace(s_marks.Count, outcome.CoarsePath);
        }
    }

    /// <summary>After a refusal: plans again, round what it learned (a spot no road was built at, a crossing with no bridge), while
    /// it learns more, the player waiting or not. With nothing more to try, what it learned is forgotten: a spot refused on one
    /// road may do on the next.</summary>
    private static void LookOnOrGiveUp(bool lookOn, bool withLiveTail)
    {
        if (!lookOn)
        {
            s_lookingForAWayRound = false;
            ForgetLearned();
            return;
        }
        bool tail = withLiveTail && !s_tetherPaused && s_liveTarget.HasValue && HoeRoadSurveyor.IsSurveyModeActive;
        if (tail)
        {
            s_lastPlannedLiveTarget = s_liveTarget;
            s_lastLivePlanTime = Time.unscaledTime;
        }
        TriggerPlan(includeLiveTail: tail, keepExistingPreview: true);
        s_lookingForAWayRound = true;
    }

    private static List<Vector2> BuildEffectiveMarks(bool includeLiveTail, out int pinnedCount, out PlayerRoadMode mode)
    {
        pinnedCount = s_marks.Count;
        mode = s_marks.Count == 0 ? PlayerRoadMode.AutoConnectToRoad : s_mode;
        var list = new List<Vector2>(s_marks.Count + 1);
        list.AddRange(s_marks);
        PlayerRoadSettings settings = (s_snapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized();
        if (includeLiveTail && s_liveTarget.HasValue && list.Count < settings.MaxGuideMarks)
        {
            Vector2 live = s_liveTarget.Value;
            if (list.Count == 0 || Vector2.Distance(list[list.Count - 1], live) >= LiveTailMinDistance)
                list.Add(live);
        }
        else if (list.Count == 0 && s_tetherPaused && s_lastPlannedMarks.Count > 0)
        {
            // Keep a Tether-OFF frozen live trail re-plannable when a background staged island updates the network version.
            list.AddRange(s_lastPlannedMarks);
            mode = PlayerRoadMode.AutoConnectToRoad;
        }
        return list;
    }

    private static void PrewarmSnapshot(Vector2 center)
    {
        int curVersion = RoadSpatialGrid.RoadNetworkVersion;
        bool valid = s_snapshot != null && s_snapshot.NetworkVersion == curVersion && s_snapshot.Covers(center, 64f);
        if (valid) return;
        RequestSnapshot(center, then: null);
    }

    /// <summary>Asks the server for the area's snapshot, unless one was asked for in the last three seconds.</summary>
    private static void RequestSnapshot(Vector2 center, Action<PlayerRoadSnapshot>? then)
    {
        if (s_snapshotInFlight && (Time.unscaledTime - s_snapshotRequestTime) < 3f) return;
        s_snapshotInFlight = true;
        s_snapshotRequestTime = Time.unscaledTime;
        PlayerRoadSettings snapSettings = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer)
            ? PlayerRoadSettings.Current.ForFreeBuild()
            : PlayerRoadSettings.Current;
        PlayerRoadSync.RequestSnapshot(center, PlayerRoadSnapshot.MaxAllowedRadius(snapSettings), snap =>
        {
            s_snapshotInFlight = false;
            s_snapshot = snap;
            then?.Invoke(snap);
        });
    }

    private static void TriggerPlan(bool includeLiveTail, bool keepExistingPreview)
    {
        CancelWorker();
        s_lookingForAWayRound = false;
        List<Vector2> effectiveMarks = BuildEffectiveMarks(includeLiveTail, out int pinnedCount, out PlayerRoadMode mode);
        if (effectiveMarks.Count == 0) { s_state = ClientPlanState.Idle; return; }

        // In OutwardFromRoad mode, a single mark on the road only anchors the start; wait for player to walk outward or pin a 2nd mark.
        if (mode == PlayerRoadMode.OutwardFromRoad && effectiveMarks.Count < 2)
        {
            s_dots.Clear();
            s_coarsePath.Clear();
            s_lastPlannedMarks.Clear();
            s_cost = null;
            s_refusal = null;
            s_hasLiveTail = false;
            s_pinnedLengthMeters = 0f;
            s_state = ClientPlanState.Idle;
            s_statusBanner = "The new road starts here. Walk on to scout its path.";
            PrewarmSnapshot(effectiveMarks[0]);
            return;
        }

        int curVersion = RoadSpatialGrid.RoadNetworkVersion;
        Island? curIsland = WorldGenerator.instance != null
            ? PlayerRoadPolicy.FindIslandNear(RoadRules.OfNetwork, effectiveMarks[0])
            : null;
        string curIslandKey = PlayerRoadLedger.IslandKeyOf(curIsland);
        bool snapshotValid = s_snapshot != null
            && s_snapshot.NetworkVersion == curVersion
            && string.Equals(s_snapshot.IslandKey, curIslandKey, StringComparison.Ordinal)
            && effectiveMarks.All(m => s_snapshot.Covers(m, 32f));

        if (!snapshotValid)
        {
            if (!keepExistingPreview)
            {
                s_state = ClientPlanState.RequestingSnapshot;
                s_statusBanner = "Surveying the land...";
            }
            RequestSnapshotAndPlan(effectiveMarks[0], includeLiveTail, keepExistingPreview);
            return;
        }

        if (!s_snapshot!.IslandHasNetwork)
        {
            s_refusal = RoadExtensionMessages.NoNetworkOnIsland(effectiveMarks[0]);
            s_statusBanner = s_refusal.Message;
            s_dots.Clear();
            s_coarsePath.Clear();
            s_cost = null;
            s_state = ClientPlanState.Refused;
            return;
        }

        StartBackgroundPlan(s_snapshot!, effectiveMarks, pinnedCount, mode, keepExistingPreview);
    }

    private static void RequestSnapshotAndPlan(Vector2 center, bool includeLiveTail, bool keepExistingPreview)
    {
        RequestSnapshot(center, snap =>
        {
            if (IsLocked) return;
            List<Vector2> latestMarks = BuildEffectiveMarks(includeLiveTail && HoeRoadSurveyor.IsSurveyModeActive, out int pinnedCount, out PlayerRoadMode mode);
            if (latestMarks.Count == 0) return;
            if (mode == PlayerRoadMode.OutwardFromRoad && latestMarks.Count < 2) return;
            StartBackgroundPlan(snap, latestMarks, pinnedCount, mode, keepExistingPreview);
        });
    }

    private static void StartBackgroundPlan(
        PlayerRoadSnapshot snapshot,
        List<Vector2> marksCopy,
        int pinnedCount,
        PlayerRoadMode mode,
        bool keepExistingPreview)
    {
        CancelWorker();
        s_confirmOwnZonesArmed = false;
        WorldGenerator? world = WorldGenerator.instance;
        if (world == null || !RoadLifecycleManager.HasNetwork)
        {
            s_refusal = RoadExtensionMessages.NetworkNotReady();
            s_state = ClientPlanState.Refused;
            return;
        }

        RoadRules rules = RoadRules.OfNetwork;
        int netVersion = RoadSpatialGrid.RoadNetworkVersion;
        string playerId = PlayerRoadSync.LocalPlayerId();
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Island? island = PlayerRoadPolicy.FindIslandNear(rules, marksCopy[0]);
        var cts = new CancellationTokenSource();
        s_cancel = cts;
        s_isLiveRefresh = keepExistingPreview;
        if (!keepExistingPreview)
        {
            s_state = ClientPlanState.Planning;
            s_statusBanner = "Scouting a path...";
        }

        bool freeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        CancellationToken ct = cts.Token;
        s_learnedAtPlanStart = LearnedRevision;
        List<Vector2>? saved = pinnedCount == s_marks.Count ? PlayerRoadSavedRoutes.Through(pinnedCount) : null;
        s_worker = Task.Run(
            () => RunClientPlan(world, rules, snapshot, island, marksCopy, mode, netVersion, playerId, nowUnix, ct, pinnedCount, freeBuild, saved),
            ct);
    }

    private static void CancelWorker()
    {
        s_activeFinder = null;
        if (s_cancel != null)
        {
            try { s_cancel.Cancel(); } catch { }
            s_cancel.Dispose();
            s_cancel = null;
        }
        s_worker = null;
    }

    // ── Dev / screenshot helpers (gated on cheats enabled; also usable via cli_call or ConsoleCommands) ──

    internal static string DevPlanRoute(float x1, float z1, float x2, float z2)
    {
        if (Console.instance == null || !Console.instance.IsCheatsEnabled())
            return "Requires devcommands.";
        Clear();
        EnsureSubscribed();
        s_mode = PlayerRoadMode.OutwardFromRoad;
        s_marks.Add(new Vector2(x1, z1));
        s_marks.Add(new Vector2(x2, z2));
        TriggerPlan(includeLiveTail: false, keepExistingPreview: false);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "Planned dev route ({0:F1}, {1:F1}) -> ({2:F1}, {3:F1}); state={4}", x1, z1, x2, z2, s_state);
    }

    internal static string DevFillNearestYard(float percent)
    {
        if (Console.instance == null || !Console.instance.IsCheatsEnabled())
            return "Requires devcommands.";
        Player? p = Player.m_localPlayer;
        if (p == null || ZNetScene.instance == null) return "No local player.";
        PlayerRoadConstructionYardComponent? best = null;
        float bestDist = float.MaxValue;
        foreach (PlayerRoadConstructionYardComponent yd in UnityEngine.Object.FindObjectsByType<PlayerRoadConstructionYardComponent>(FindObjectsSortMode.None))
        {
            if (yd == null) continue;
            float d = Vector3.Distance(p.transform.position, yd.transform.position);
            if (d < bestDist) { bestDist = d; best = yd; }
        }
        if (best == null) return "No Construction Yard loaded nearby.";
        Container? c = best.GetComponent<Container>();
        ZNetView? nview = best.GetComponent<ZNetView>();
        if (c == null || nview == null || !nview.IsValid()) return "Construction Yard container invalid.";
        Dictionary<string, int> req = PlayerRoadConstructionYard.DecodeDict(nview.GetZDO().GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        Inventory? inv = c.GetInventory();
        if (inv == null) return "Construction Yard inventory null.";
        float pct = Mathf.Clamp(percent, 0f, 100f);
        inv.RemoveAll();
        var summary = new System.Text.StringBuilder();
        foreach (var kv in req)
        {
            int amt = Mathf.RoundToInt(kv.Value * (pct / 100f));
            if (summary.Length > 0) summary.Append(", ");
            summary.Append(kv.Key).Append('=').Append(amt).Append('/').Append(kv.Value);
            if (amt <= 0) continue;
            GameObject? prefab = ZNetScene.instance.GetPrefab(kv.Key);
            if (prefab == null || !prefab.TryGetComponent(out ItemDrop drop)) continue;
            int maxStack = Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
            int left = amt;
            while (left > 0)
            {
                int batch = Math.Min(left, maxStack);
                if (!inv.AddItem(prefab, batch)) break;
                left -= batch;
            }
        }
        c.Save();
        best.RefreshYardVisuals(force: true);
        Vector3 pos = best.transform.position;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "Yard at ({0:F1}, {1:F1}, {2:F1}) yaw={3:F1} set to {4:F0}% ({5})",
            pos.x, pos.y, pos.z, best.transform.eulerAngles.y, pct, summary);
    }

    internal static string DevOpenNearestYard(bool close)
    {
        if (Console.instance == null || !Console.instance.IsCheatsEnabled())
            return "Requires devcommands.";
        if (close)
        {
            InventoryGui.instance?.Hide();
            return "Closed InventoryGui.";
        }
        Player? p = Player.m_localPlayer;
        if (p == null) return "No local player.";
        PlayerRoadConstructionYardComponent? best = null;
        float bestDist = float.MaxValue;
        foreach (PlayerRoadConstructionYardComponent yd in UnityEngine.Object.FindObjectsByType<PlayerRoadConstructionYardComponent>(FindObjectsSortMode.None))
        {
            if (yd == null) continue;
            float d = Vector3.Distance(p.transform.position, yd.transform.position);
            if (d < bestDist) { bestDist = d; best = yd; }
        }
        if (best == null) return "No Construction Yard loaded nearby.";
        Container? c = best.GetComponent<Container>();
        if (c == null) return "No Container on yard.";
        c.Interact(p, false, false);
        return "Opened nearest Construction Yard UI.";
    }
}
