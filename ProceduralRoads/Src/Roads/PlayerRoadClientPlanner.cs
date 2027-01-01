using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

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

    /// <summary>Maximum time (seconds) to wait for the server's answer to a road built or torn up before unlocking the surveyor.</summary>
    public const float ServerAnswerSeconds = 30f;

    /// <summary>Confirmation window (seconds) for pressing twice to tear up the player's last built road.</summary>
    public const float UndoLastConfirmWindowSeconds = 5f;

    /// <summary>What the player currently wants planned: placed stakes, live aim, resting aim, and network/settings context.</summary>
    private sealed class WantedRoute
    {
        public readonly List<Vector2> Marks = new();
        public PlayerRoadMode Mode = PlayerRoadMode.AutoConnectToRoad;
        public Vector2? LiveTarget;
        public Vector2? LastPlannedLiveTarget;
        public float LastLivePlanTime;
        public Vector2? RestAt;
        public Vector2? PlannedAtRest;
        public float RestSince;
        public bool ToWhereItRests;
        public Vector2? CommittedAt;
        public bool StakedAsked;
        public int PlannedNetworkVersion;
        public bool? LastFreeBuildState;
        public long? RestoredStakesForWorld;

        public void ClearLiveTarget()
        {
            LiveTarget = null;
            LastPlannedLiveTarget = null;
        }
    }

    /// <summary>
    /// Immutable coherent snapshot of everything currently shown to the player (dots, coarse path, stairs, cost, refusal,
    /// lengths, counts, rocks, and lazily derived yard layout). Swapped atomically so no shown field can ever drift out of sync.
    /// </summary>
    private sealed record ShownRoute
    {
        public static readonly ShownRoute Empty = new();

        public ClientPlanOutcome? Outcome { get; init; }
        public bool FreeBuild { get; init; }
        public IReadOnlyList<PreviewDot> Dots { get; init; } = Array.Empty<PreviewDot>();
        public IReadOnlyList<Vector2> CoarsePath { get; init; } = Array.Empty<Vector2>();
        public IReadOnlyList<(Vector2 from, Vector2 to)> StairSteps { get; init; } = Array.Empty<(Vector2 from, Vector2 to)>();
        public IReadOnlyList<Vector2> PlannedMarks { get; init; } = Array.Empty<Vector2>();
        public PlayerRoadCostBreakdown? Cost { get; init; }
        public RoadExtensionRefusal? Refusal { get; init; }
        public float LengthMeters { get; init; }
        public float RankedMeters { get; init; }
        public float PinnedLengthMeters { get; init; }
        public int BridgeCount { get; init; }
        public int StairCount { get; init; }
        public bool HasLiveTail { get; init; }
        public string BetterNote { get; init; } = string.Empty;
        public (IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones) Rocks { get; init; } = (Array.Empty<RockClearance>(), null);

        public static ShownRoute From(
            ClientPlanOutcome outcome,
            bool freeBuild,
            List<PreviewDot> dots,
            (IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones) rocks,
            string betterNote = "") => new()
        {
            Outcome = outcome,
            FreeBuild = freeBuild,
            Dots = dots,
            CoarsePath = new List<Vector2>(outcome.CoarsePath),
            StairSteps = new List<(Vector2 from, Vector2 to)>(outcome.StairSteps),
            PlannedMarks = new List<Vector2>(outcome.PlannedMarks),
            Cost = outcome.Cost,
            Refusal = outcome.Refusal,
            LengthMeters = outcome.LengthMeters,
            RankedMeters = outcome.RankedMeters,
            PinnedLengthMeters = outcome.PinnedLengthMeters,
            BridgeCount = outcome.BridgeCount,
            StairCount = outcome.StairCount,
            HasLiveTail = outcome.HasLiveTail,
            BetterNote = betterNote,
            Rocks = rocks,
        };

        public static ShownRoute RefusedOnly(
            RoadExtensionRefusal refusal,
            List<PreviewDot> dots,
            (IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones) rocks) => new()
        {
            Dots = dots,
            Refusal = refusal,
            Rocks = rocks,
        };

        public static ShownRoute PendingStaked(List<PreviewDot> stakedDots) => new()
        {
            Dots = stakedDots,
        };

        public ShownRoute WithLastMark(Vector2 pt)
        {
            if (PlannedMarks.Count == 0) return this;
            var copy = new List<Vector2>(PlannedMarks);
            copy[copy.Count - 1] = pt;
            return this with { PlannedMarks = copy };
        }

        public ShownRoute KeepingDotsOnly() => new() { Dots = Dots };
    }

    /// <summary>In-flight background search state, left-behind search, and unfinished stair carry-over.</summary>
    private sealed class ActiveSearch
    {
        public CancellationTokenSource? Cancel;
        public Task<ClientPlanOutcome>? Worker;
        public CancellationTokenSource Aimed = new();
        public bool IsLiveRefresh;
        public bool LookingForAWayRound;
        public PlayerRoadTry Try;
        public float StartedAt;
        public bool IsFresh;
        public float FreshSeconds;
        public Vector2? LookedFrom;
        public float? BetterAt;
        public volatile Tuple<CancellationToken, ClientPlanOutcome>? Early;
        public volatile Tuple<CancellationToken, ClientPlanOutcome>? BetterSoFar;
        public (bool includeLiveTail, bool keepExistingPreview, PlayerRoadTry search)? OnceIslandsKnown;
        public int AnswersDropped;
        public (Task<ClientPlanOutcome> work, CancellationTokenSource stop, Vector2 aim, int stakes, int version)? Left;
        public UnfinishedWay? Unfinished;
        public bool Searched;

        public bool IsRunning => Worker != null && !Worker.IsCompleted;
    }

    /// <summary>Server commit round-trip, placed verifying yard, and player self-undo state.</summary>
    private sealed class PendingCommit
    {
        public bool WaitingForLocalRollout;
        public string PendingDoneMessage = string.Empty;
        public float AskedServerAt;
        public bool ServerWaits;
        public Vector2? PendingYardPosition;
        public int PendingSiteWoodConsumed;
        public int PendingWoodRefundToDeliver;
        public long LastBuiltUnixUtc;
        public float UndoLastArmedUntil;
        public bool UndoLastInFlight;
    }

    private static readonly WantedRoute s_wanted = new();
    private static ShownRoute s_shown = ShownRoute.Empty;
    private static readonly ActiveSearch s_search = new();
    private static readonly PendingCommit s_commit = new();

    private static PlayerRoadSnapshot? s_snapshot;
    private static readonly AskedAgain s_snapshotAsked = new();
    private static ClientPlanState s_state = ClientPlanState.Idle;
    private static string s_statusBanner = string.Empty;
    private static bool s_subscribedNetworkChange;
    /// <summary>The plan the server warned of, that the player's own buildings are near it: built once it is asked for again, for as long as that plan is
    /// the one shown, however often another was shown between.</summary>
    private static ClientPlanOutcome? s_warnedOf;
    private static readonly PlayerRoadSettings.Watch s_settings = new();
    private const string WaitsForIslands = "Waiting for roads being built elsewhere...";

    /// <summary>What the road shown is better by than the one shown before it; empty for one that took no other's place.</summary>
    internal static string BetterNote => s_shown.BetterNote;
    /// <summary>Whether a road is shown and a better one is looked for.</summary>
    internal static bool SeeksBetter => s_search.Try == PlayerRoadTry.Better && IsRefreshingLive;
    /// <summary>Whether the search that was refused was the thorough one, and nothing is searched now: nothing is left to try there.</summary>
    internal static bool EveryWayTried => s_state == ClientPlanState.Refused && s_search.Try == PlayerRoadTry.Full && s_search.Worker == null;
    /// <summary>The road through the stakes alone is asked for: waited for, or searched, quickly and with full effort. None is planned on to the aim before
    /// that ends.</summary>
    private static bool StakedOwed => s_wanted.StakedAsked && (s_search.Worker != null || s_snapshotAsked.Awaits || s_search.OnceIslandsKnown != null);

    /// <summary>True while a committed road is verifying, rolling out terrain/structures, or undoing (all survey commands locked).</summary>
    public static bool IsLocked => s_state == ClientPlanState.Submitting || s_commit.WaitingForLocalRollout || s_commit.UndoLastInFlight;

    /// <summary>True while a player self-undo request is in flight with the server.</summary>
    internal static bool IsUndoInFlight => s_commit.UndoLastInFlight;

    /// <summary>True while the double-press confirmation window for undoing the player's last built road is armed.</summary>
    public static bool IsSelfUndoArmed => s_commit.UndoLastArmedUntil > Time.unscaledTime;

    /// <summary>True after the server warned that the current route passes near this player's own structures, awaiting a second confirmation.</summary>
    public static bool IsConfirmOwnZonesArmed => s_warnedOf != null && ReferenceEquals(s_shown.Outcome, s_warnedOf);

    /// <summary>Records that the local player just built a road (commit or funded yard completion) for the self-undo grace window.</summary>
    internal static void NotifyRoadBuilt(long? nowUnixUtc = null)
    {
        s_commit.LastBuiltUnixUtc = nowUnixUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        s_commit.UndoLastArmedUntil = 0f;
    }

    /// <summary>Clears local self-undo tracking (on world unload or after self-undo completes).</summary>
    internal static void ClearLastBuilt()
    {
        s_commit.LastBuiltUnixUtc = 0L;
        s_commit.UndoLastArmedUntil = 0f;
        s_commit.UndoLastInFlight = false;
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
        if (s_commit.LastBuiltUnixUtc <= 0L) return 0;
        PlayerRoadSettings clean = settings.Sanitized();
        if (!clean.Enabled || clean.PlayerUndoWindowSeconds < 0) return 0;
        if (clean.PlayerUndoWindowSeconds == 0)
        {
            unlimited = true;
            return 0;
        }
        long now = nowUnixUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long elapsed = Math.Max(0L, now - s_commit.LastBuiltUnixUtc);
        long remaining = clean.PlayerUndoWindowSeconds - elapsed;
        return remaining > 0L ? (int)Math.Min(int.MaxValue, remaining) : 0;
    }

    /// <summary>
    /// Handles Valheim's native Remove button while Mark Road is selected with no stakes placed: first press arms a 5-second confirmation window;
    /// second press within that window sends the server-authoritative self-undo request.
    /// </summary>
    internal static bool TryTriggerSelfUndo(PlayerRoadSettings settings, out string centerMessage)
    {
        centerMessage = string.Empty;
        if (IsLocked) return false;
        int remaining = GetSelfUndoRemainingSeconds(settings, out bool unlimited);
        if (!unlimited && remaining <= 0)
        {
            s_commit.UndoLastArmedUntil = 0f;
            return false;
        }

        if (Time.unscaledTime > s_commit.UndoLastArmedUntil)
        {
            s_commit.UndoLastArmedUntil = Time.unscaledTime + UndoLastConfirmWindowSeconds;
            string undoKey = HoeRoadSurveyor.RemovePromptLabel();
            centerMessage = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Press [{0}] again within {1:F0} s to tear up the last road you built.",
                undoKey, UndoLastConfirmWindowSeconds);
            return true;
        }

        s_commit.UndoLastArmedUntil = 0f;
        s_commit.UndoLastInFlight = true;
        s_commit.AskedServerAt = Time.unscaledTime;
        s_commit.ServerWaits = false;
        s_statusBanner = "Tearing up your last road...";
        centerMessage = s_statusBanner;

        PlayerRoadSync.RequestPlayerUndoLast((ok, msg, clearEligible) =>
        {
            s_commit.UndoLastInFlight = false;
            if (ok)
            {
                ClearLastBuilt();
                ForgetLearned();
                s_snapshot = null;
                s_snapshotAsked.Forget();
                s_wanted.CommittedAt = null;
                // Told late, a road being built since is still being built.
                if (s_state != ClientPlanState.Submitting) s_state = ClientPlanState.Idle;
            }
            else if (clearEligible)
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
        string Waited(string what) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} ({1:F0} s)", what, Mathf.Max(0f, Time.unscaledTime - s_commit.AskedServerAt));
        if (s_commit.UndoLastInFlight)
            return s_commit.ServerWaits ? Waited(WaitsForIslands) : "Tearing up your last road...";
        if (s_commit.WaitingForLocalRollout || ManualRoadApplication.Active)
        {
            var (applied, total) = ManualRoadApplication.Terrain;
            if (total > 0 && applied < total)
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(100f * applied / total), 0, 100);
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Laying the road... {0}%", pct);
            }
            var (piecesDone, piecesTotal, drainingStructures) = ManualRoadApplication.Pieces;
            if (drainingStructures && piecesTotal > 0)
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(100f * piecesDone / piecesTotal), 0, 100);
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Raising bridges and stairs... {0}%", pct);
            }
            return "Laying the road...";
        }
        if (s_commit.PendingYardPosition.HasValue)
            return Waited(s_commit.ServerWaits ? WaitsForIslands : "Setting up Road Supplies...");
        return Waited(s_commit.ServerWaits ? WaitsForIslands : "Measuring the ground...");
    }

    /// <summary>Where the slim Road Yard is being built while the server verifies the route.</summary>
    public static Vector2? PendingYardPosition => s_state == ClientPlanState.Submitting ? s_commit.PendingYardPosition : null;

    private const string NoRouteReady = "No route is ready to build yet.";

    /// <summary>Why the road staked cannot be built now, in the player's words, and whether that is a refusal; null where it can.</summary>
    internal static string? WhyNotReady(out bool refused)
    {
        refused = false;
        if (IsLocked) return BuildProgressStatus();
        if (s_state == ClientPlanState.Ready && !s_shown.HasLiveTail && s_shown.CoarsePath.Count >= 2) return null;
        // One stake, where the road starts.
        if (s_state == ClientPlanState.Idle) return s_statusBanner;
        refused = s_state == ClientPlanState.Refused && !IsRefreshingLive;
        return refused ? s_shown.Refusal?.Message ?? s_statusBanner : "Scouting a path...";
    }

    /// <summary>The player builds the road staked, one that needs no materials, at <paramref name="stakeWorldPos"/>. Asked again after the
    /// server's warning of the player's own buildings, it goes on.</summary>
    internal static void BuildFromStake(Player player, Vector3? stakeWorldPos = null)
    {
        Vector3 checkPos = stakeWorldPos ?? player.transform.position;
        if (!HoeRoadSurveyor.HasRequiredCraftingStationAt(checkPos, player))
        {
            player.Message(MessageHud.MessageType.Center, WrapCenterMessage(RoadExtensionMessages.CraftingStationRequired().Message));
            return;
        }
        ConfirmCommit(null, out string msg);
        player.Message(MessageHud.MessageType.TopLeft, msg);
    }

    /// <summary>
    /// Builds the slim Crane + Supply Boxes at the last survey stake when the player interacts with it (<c>[E]</c>):
    /// requires a nearby Stonecutter (honoring <c>NoWorkbench</c>) and <see cref="RoadSupplies.WoodToBuild"/> Wood
    /// (honoring <c>NoBuildCost</c> / Free Build; refunded cleanly if the server refuses).
    /// </summary>
    internal static bool BuySlimSiteAtLastStake(Player player, out string feedback)
    {
        feedback = string.Empty;
        if (IsLocked)
        {
            feedback = BuildProgressStatus();
            return false;
        }
        IReadOnlyList<Vector2> commitMarks = s_wanted.Marks.Count > 0 ? s_wanted.Marks : s_shown.PlannedMarks;
        if (commitMarks.Count == 0)
        {
            feedback = "Place survey stakes first.";
            player.Message(MessageHud.MessageType.Center, feedback);
            return false;
        }
        if (s_state != ClientPlanState.Ready || s_shown.HasLiveTail || s_shown.CoarsePath.Count < 2)
        {
            feedback = s_shown.Refusal?.Message ?? NoRouteReady;
            player.Message(MessageHud.MessageType.Center, WrapCenterMessage(feedback));
            return false;
        }
        Vector2 lastStake = commitMarks[commitMarks.Count - 1];
        Vector3 siteWorld = new(lastStake.x, RoadSuppliesGround.At(lastStake), lastStake.y);
        if (!HoeRoadSurveyor.RequiresConstructionYard(player))
        {
            BuildFromStake(player, siteWorld);
            feedback = s_statusBanner;
            return true;
        }
        if (WhyCannotBuySlimSite(player, siteWorld, out int woodCost) is { } blockReason)
        {
            feedback = blockReason;
            player.Message(MessageHud.MessageType.Center, WrapCenterMessage(feedback));
            return false;
        }
        int woodConsumed = woodCost > 0
            ? PlayerRoadFunding.RemoveFromInventory(player.GetInventory(), RoadSupplies.Wood, woodCost)
            : 0;
        if (ConfirmCommit(lastStake, out feedback, woodConsumed))
        {
            player.Message(MessageHud.MessageType.TopLeft, feedback);
            return true;
        }
        if (woodConsumed > 0)
        {
            s_commit.PendingWoodRefundToDeliver += woodConsumed;
            TryDeliverPendingWoodRefund();
        }
        if (!string.IsNullOrEmpty(feedback))
            player.Message(MessageHud.MessageType.Center, WrapCenterMessage(feedback));
        return false;
    }

    /// <summary>Single owner checking whether <paramref name="player"/> can build the Road Yard at <paramref name="siteWorld"/> right now (Stonecutter + Wood cost).</summary>
    internal static string? WhyCannotBuySlimSite(Player player, Vector3 siteWorld, out int woodCost)
    {
        woodCost = SiteWoodCost(player);
        bool hasCutter = HoeRoadSurveyor.HasRequiredCraftingStationAt(siteWorld, player);
        int heldWood = woodCost > 0 ? PlayerRoadFunding.CountInInventory(player.GetInventory(), RoadSupplies.Wood) : woodCost;
        bool hasWood = heldWood >= woodCost;
        if (!hasCutter && !hasWood)
            return $"Requires a nearby Stonecutter and {woodCost} Wood ({heldWood}/{woodCost}).";
        if (!hasCutter)
            return RoadExtensionMessages.CraftingStationRequired().Message;
        if (!hasWood)
            return $"Requires {woodCost} Wood to set up Road Supplies ({heldWood}/{woodCost}).";
        return null;
    }

    /// <summary>Single owner of the Wood cost to build a Road Yard at the last stake (0 under Free Build or NoBuildCost).</summary>
    internal static int SiteWoodCost(Player? player) =>
        RoadSupplies.RefundsBuildWood && !PlayerRoadFunding.IsFreeBuild(player) ? RoadSupplies.WoodToBuild : 0;

    private static void RefundPendingSiteWood()
    {
        int refund = s_commit.PendingSiteWoodConsumed;
        s_commit.PendingSiteWoodConsumed = 0;
        if (refund <= 0) return;
        s_commit.PendingWoodRefundToDeliver += refund;
        TryDeliverPendingWoodRefund();
    }

    private static void TryDeliverPendingWoodRefund()
    {
        if (s_commit.PendingWoodRefundToDeliver <= 0) return;
        if (Player.m_localPlayer is not { } player || player.IsDead() || player.GetInventory() == null) return;
        int amount = s_commit.PendingWoodRefundToDeliver;
        s_commit.PendingWoodRefundToDeliver = 0;
        PlayerRoadFunding.GiveOrDrop(player.GetInventory(), player.transform.position, RoadSupplies.Wood, amount);
    }

    private static Vector2? s_syncedOwnYard;

    /// <summary>Where the server says the player's own yard stands; null for none, or while it has not said.</summary>
    internal static Vector2? OwnYardAt => s_snapshot?.OwnYard ?? s_syncedOwnYard;

    /// <summary>Updates the server-known position of the local player's Road Yard (pushed on login policy sync and snapshots) and refreshes the minimap pin.</summary>
    internal static void SetSyncedOwnYard(Vector2? at)
    {
        s_syncedOwnYard = at;
        if (s_snapshot != null) s_snapshot.OwnYard = at;
        RoadSuppliesSite.SyncYardMapPin(Player.m_localPlayer, force: true);
    }

    /// <summary>The yard at <paramref name="at"/> is gone, however it went: the player's own, where it is that one, stands no more.</summary>
    internal static void YardIsGone(Vector2 at)
    {
        if (s_snapshot is { OwnYard: Vector2 own } snapshot && Vector2.Distance(own, at) < 1f) snapshot.OwnYard = null;
        if (s_syncedOwnYard is Vector2 synced && Vector2.Distance(synced, at) < 1f) s_syncedOwnYard = null;
        RoadSuppliesSite.InvalidateActivePlayerYardCache();
        RoadSuppliesSite.SyncYardMapPin(Player.m_localPlayer, force: true);
    }

    /// <summary>What the server said of the land and of the player is asked again.</summary>
    internal static void ForgetSnapshot()
    {
        s_snapshot = null;
        s_snapshotAsked.Forget();
        s_wanted.LastPlannedLiveTarget = null;
    }

    /// <summary>Farther than this from the last stake no road goes on, where the server sets no limit.</summary>
    private const float FarthestOnward = 1000f;

    /// <summary>Whether <paramref name="point"/> is farther from the last stake than any road may be long, and how far: the plan cannot go on there, and a stake placed there starts another.</summary>
    internal static bool PlanIsOutOfReach(Vector2 point, out float away)
    {
        away = s_wanted.Marks.Count == 0 ? 0f : Vector2.Distance(s_wanted.Marks[s_wanted.Marks.Count - 1], point);
        float most = PlayerRoadSettings.Current.Sanitized().MaxExtensionLength;
        return away > (most > 0f ? most : FarthestOnward);
    }

    public static ClientPlanState State => s_state;
    public static PlayerRoadMode Mode => s_wanted.Mode;
    public static IReadOnlyList<Vector2> Marks => s_wanted.Marks;
    public static IReadOnlyList<PreviewDot> PreviewDots => s_shown.Dots;
    /// <summary>What the last road shown needs clear of rock, and the zones it writes (<see cref="ClientPlanOutcome.Clearances"/>).</summary>
    internal static (IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones) Rocks => s_shown.Rocks;
    public static IReadOnlyList<Vector2> CoarsePath => s_shown.CoarsePath;
    public static PlayerRoadCostBreakdown? Cost => s_shown.Cost;
    public static RoadExtensionRefusal? Refusal => s_shown.Refusal;
    public static float LengthMeters => s_shown.LengthMeters;
    public static float PinnedLengthMeters => s_shown.PinnedLengthMeters;
    public static bool HasLiveTail => s_shown.HasLiveTail;
    public static bool IsRefreshingLive => s_search.IsLiveRefresh && s_search.IsRunning;
    /// <summary>Whether <paramref name="point"/> is too close to the last stake, or to where its road ends, for the road on to it.</summary>
    public static bool TooCloseToLastStake(Vector2 point) =>
        s_wanted.Marks.Count > 0 && (Vector2.Distance(s_wanted.Marks[s_wanted.Marks.Count - 1], point) < MinPinSpacingMeters
            || PlayerRoadSavedRoutes.Through(s_wanted.Marks.Count) is { } route && Vector2.Distance(route.End, point) < MinPinSpacingMeters);
    public static int BridgeCount => s_shown.BridgeCount;
    public static int StairCount => s_shown.StairCount;
    public static string StatusBanner => s_statusBanner;
    public static bool HasActivePlan => s_wanted.Marks.Count > 0 || s_shown.Dots.Count > 0 || s_state != ClientPlanState.Idle;

    internal static void EnsureSubscribed()
    {
        if (s_subscribedNetworkChange) return;
        s_subscribedNetworkChange = true;
        RoadNetworkSync.NetworkChanged += OnNetworkChanged;
    }

    private static void OnNetworkChanged(int newVersion)
    {
        ForgetLearned();
        PlayerRoadSavedRoutes.ForgetFound();
        IslandMemos.End(0);
        if (!PlansOnAnotherNetwork(s_wanted.Marks.Count, s_shown.HasLiveTail, s_state, s_wanted.LiveTarget.HasValue)) return;
        if (s_state == ClientPlanState.Idle || s_state == ClientPlanState.Committed || IsLocked) return;
        if (newVersion == s_wanted.PlannedNetworkVersion) return;

        // Silently refresh snapshot & planned network version in the background (distant staged islands publishing
        // bump RoadNetworkVersion even when nothing changed near the player) without flashing a fake conflict error.
        CancelWorker();
        s_snapshot = null;
        s_snapshotAsked.Forget();
        s_wanted.LastPlannedLiveTarget = null;
        // A refusal with no road of its own is what the player reads until there is another answer.
        bool refused = s_state == ClientPlanState.Refused && s_shown.Outcome is not { Dots.Count: > 0 };
        if (!refused && s_shown.Refusal != null) s_shown = s_shown with { Refusal = null };
        TriggerPlan(includeLiveTail: ToTheAim(), keepExistingPreview: refused || s_shown.Dots.Count > 0);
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
            // A road being built is told of until it is done, the Hoe in hand or not.
            if (IsLocked) return;
            if (s_wanted.Marks.Count == 0)
            {
                ClearLiveOnly();
                LetGoOfWhatWasSearched();
            }
            else if (s_shown.HasLiveTail || s_wanted.LiveTarget.HasValue)
            {
                // The road staked alone, for the player to look over: the Hoe is put away, or a stake is aimed at. Asked for already, it goes on.
                s_wanted.ClearLiveTarget();
                if (s_state != ClientPlanState.Committed && (!StakedOwed || s_shown.HasLiveTail)) ShowOrPlanStaked();
            }
            return;
        }

        EnsureSubscribed();
        ReadStructuresOnce();
        if (WorldGenerator.instance != null) BiomeBlendedHeight.KeepGround(WorldGenerator.instance);
        if (IsLocked) return;
        if (!target.HasValue) return;

        Vector2 pt = target.Value;
        if (!RoadConstants.InWorld(pt)) return;

        if (s_state == ClientPlanState.Committed)
        {
            if (s_wanted.CommittedAt.HasValue && Vector2.Distance(pt, s_wanted.CommittedAt.Value) < LiveTailMinDistance)
                return;
            s_state = ClientPlanState.Idle;
            s_wanted.CommittedAt = null;
            s_wanted.LastPlannedLiveTarget = null;
        }

        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled) return;

        // Another plan starts here, once the player places a stake: nothing is looked for from the old one.
        if (PlanIsOutOfReach(pt, out float away))
        {
            CancelWorker();
            s_search.IsLiveRefresh = false;
            s_wanted.ClearLiveTarget();
            DropShownRoute();
            s_state = ClientPlanState.Idle;
            s_statusBanner = FormattableString.Invariant($"Your road plan is {away:F0} m away, too far to go on from. Place a stake here to start a new one.");
            return;
        }

        // While walking/flying over water or low shoreline below the roadbed flood floor, stay calm instead of flashing errors.
        if (WorldGenerator.instance != null && !RoadWater.Walked(WorldGenerator.instance, pt, RoadRules.OfNetwork.OfAManualRoad()))
        {
            if (s_wanted.Marks.Count == 0 && !s_search.IsRunning)
            {
                DropShownRoute();
                s_wanted.LastPlannedLiveTarget = null;
                s_state = ClientPlanState.Idle;
                float g = RoadWater.Ground(WorldGenerator.instance, pt);
                s_statusBanner = g >= RoadWater.ShallowLine
                    ? "Too close to the river. Step onto higher ground."
                    : g > RoadWater.Surface
                    ? "Too close to the water. Step onto higher ground."
                    : "No road runs on water. Step onto dry land.";
            }
            return;
        }

        s_wanted.LiveTarget = pt;

        // 0 pins + standing directly on an existing road: wait quietly for the player to walk outward or pin a start.
        if (s_wanted.Marks.Count == 0 && PlayerRoadPolicy.IsOnRoad(pt))
        {
            CancelWorker();
            s_search.IsLiveRefresh = false;
            DropShownRoute();
            s_wanted.LastPlannedLiveTarget = null;
            s_state = ClientPlanState.Idle;
            s_statusBanner = $"On an existing road. Aim away from it to scout a new one, or press [{HoeRoadSurveyor.PinPromptLabel()}] to start here.";
            PrewarmSnapshot(pt);
            return;
        }

        // 1 pin on a road, player hasn't walked far enough away from it yet.
        if (s_wanted.Marks.Count == 1
            && s_wanted.Mode == PlayerRoadMode.OutwardFromRoad
            && Vector2.Distance(s_wanted.Marks[0], pt) < LiveTailMinDistance)
        {
            if (s_wanted.LastPlannedLiveTarget.HasValue || s_shown.HasLiveTail)
            {
                CancelWorker();
                s_search.IsLiveRefresh = false;
                DropShownRoute();
                s_wanted.LastPlannedLiveTarget = null;
                s_state = ClientPlanState.Idle;
            }
            s_statusBanner = "The new road starts here. Walk on to scout its path.";
            return;
        }

        // Standing right on top of the last pinned checkpoint (or at max checkpoints): snap cleanly to pinned route.
        bool canAppendLiveTail = s_wanted.Marks.Count == 0
            || (s_wanted.Marks.Count < settings.MaxGuideMarks && !TooCloseToLastStake(pt));
        if (!canAppendLiveTail)
        {
            if (s_shown.HasLiveTail && !s_search.IsRunning)
            {
                s_wanted.LastPlannedLiveTarget = null;
                if (!ShowsStaked()) TriggerPlan(includeLiveTail: false, keepExistingPreview: s_shown.Dots.Count > 0);
            }
            return;
        }

        if (StakedOwed) return;
        if (!RouteReaches(pt) && ShowsFound(pt)) return;

        // Debounced live refresh: re-plan when player moves >= 5 m, or interrupt early if sprinting/flying >= 18 m ahead.
        float moved = s_wanted.LastPlannedLiveTarget.HasValue
            ? Vector2.Distance(pt, s_wanted.LastPlannedLiveTarget.Value)
            : float.MaxValue;
        bool workerRunning = s_search.IsRunning;
        if (!s_wanted.RestAt.HasValue || Vector2.Distance(s_wanted.RestAt.Value, pt) > RestMoveMeters) (s_wanted.RestAt, s_wanted.RestSince) = (pt, Time.unscaledTime);
        bool timeReady = s_wanted.LastLivePlanTime <= 0f || (Time.unscaledTime - s_wanted.LastLivePlanTime >= LiveReplanMinIntervalSeconds);

        if (!workerRunning && timeReady && (moved >= LiveReplanMoveThreshold
            || (s_state == ClientPlanState.Ready && s_shown.HasLiveTail && !RouteEndReaches(pt) && moved >= RestOffMeters)))
        {
            s_wanted.LastPlannedLiveTarget = pt;
            s_wanted.LastLivePlanTime = Time.unscaledTime;
            TriggerPlan(includeLiveTail: true, keepExistingPreview: s_shown.Dots.Count > 0);
        }
        else if (PlansWhereItRests(s_wanted.PlannedAtRest is Vector2 tried ? Mathf.Min(moved, Vector2.Distance(tried, pt)) : moved, Time.unscaledTime - s_wanted.RestSince, workerRunning && s_search.Try != PlayerRoadTry.Better, s_state == ClientPlanState.Ready && s_shown.HasLiveTail))
        {
            s_wanted.LastPlannedLiveTarget = s_wanted.PlannedAtRest = pt;
            s_wanted.LastLivePlanTime = Time.unscaledTime;
            TriggerPlan(includeLiveTail: true, keepExistingPreview: true);
            s_wanted.ToWhereItRests = s_search.Worker != null;
        }
        // A long search is for where the player stands: as they move on it is left to end by itself, or stopped where they go far.
        else if (workerRunning && moved >= (s_search.Try != PlayerRoadTry.Quick ? LiveReplanMoveThreshold : LiveInterruptMoveThreshold))
        {
            if (s_search.Try == PlayerRoadTry.Full && moved < LeftSearchReach) LeaveSearching(s_wanted.LastPlannedLiveTarget!.Value);
            s_wanted.LastPlannedLiveTarget = pt;
            s_wanted.LastLivePlanTime = Time.unscaledTime;
            TriggerPlan(includeLiveTail: true, keepExistingPreview: s_shown.Dots.Count > 0);
        }
    }

    /// <summary>Shows the road found before to where the player aims again (<see cref="PlayerRoadSavedRoutes.FoundTo"/>) in place of a search; false where none is
    /// kept that holds. A long search for elsewhere near is left to end by itself.</summary>
    private static bool ShowsFound(Vector2 aim)
    {
        if (PlayerRoadSavedRoutes.FoundTo(aim, LiveReplanMoveThreshold, RoadSpatialGrid.RoadNetworkVersion, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer)) is not { } found)
            return false;
        if (s_search.Try == PlayerRoadTry.Full && s_search.IsRunning && s_wanted.LastPlannedLiveTarget is Vector2 searched && Vector2.Distance(searched, aim) < LeftSearchReach)
            LeaveSearching(searched);
        CancelWorker();
        StopUnfinished();
        s_search.OnceIslandsKnown = null;
        s_search.AnswersDropped++;
        s_search.IsLiveRefresh = s_search.LookingForAWayRound = s_wanted.ToWhereItRests = false;
        s_search.Try = PlayerRoadTry.Quick;
        s_wanted.PlannedNetworkVersion = found.NetworkVersion;
        Show(found);
        s_wanted.LastLivePlanTime = Time.unscaledTime;
        s_search.BetterAt = Time.unscaledTime + BetterAfterSeconds;
        return true;
    }

    /// <summary>The route shown is gone, whole: its dots, its path and what is told of it. What is searched, staked and said is its callers'.</summary>
    private static void DropShownRoute() => s_shown = ShownRoute.Empty;

    /// <summary>The survey is refused before there is a road to show: nothing of the last one is left, its price neither, which would have it planned
    /// again. Refused on the way to the aim, the road kept through the stakes stays shown.</summary>
    private static void RefuseWithoutARoute(RoadExtensionRefusal refusal)
    {
        var outcome = new ClientPlanOutcome { HasLiveTail = s_wanted.LiveTarget.HasValue };
        ClientPlanOutcome? staked = outcome.LeavesStaked ? StakedPlan : null;
        List<PreviewDot> dots = DotsShown(outcome, staked, Array.Empty<PreviewDot>());
        var rocks = ((staked ?? outcome).Clearances, (staked ?? outcome).Zones);
        s_shown = ShownRoute.RefusedOnly(refusal, dots, rocks);
        s_statusBanner = refusal.Message;
        s_state = ClientPlanState.Refused;
    }

    private static void ClearLiveOnly()
    {
        if (s_wanted.Marks.Count > 0) return;
        CancelWorker();
        StopUnfinished();
        PlayerRoadSearchReport.ForgetLast();
        s_wanted.ClearLiveTarget();
        s_search.IsLiveRefresh = false;
        DropShownRoute();
        s_statusBanner = string.Empty;
        s_warnedOf = null;
        s_commit.WaitingForLocalRollout = false;
        s_commit.PendingDoneMessage = string.Empty;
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
        if (s_wanted.Marks.Count >= settings.MaxGuideMarks) return RoadExtensionMessages.TooManyGuideMarks(settings.MaxGuideMarks).Message;
        if (!RoadConstants.InWorld(point)) return RoadExtensionMessages.OutOfWorld().Message;
        if (WorldGenerator.instance != null && !RoadWater.Walked(WorldGenerator.instance, point, RoadRules.OfNetwork.OfAManualRoad()))
            return RoadExtensionMessages.NotWalked(WorldGenerator.instance, point, point).Message;
        if (TooCloseToLastStake(point)) return RoadExtensionMessages.StakesTooClose(MinPinSpacingMeters);
        if (s_snapshot != null && SnapshotFresh(s_snapshot))
        {
            PlayerRoadSync.WithLoadedWards(s_snapshot, PlayerRoadSync.LocalPlayerCreatorUid());
            if (s_snapshot.BlocksPoint(point, out RoadExtensionRefusalCode blocked, out Vector2? hit))
                return RoadExtensionMessages.Blocked(blocked, point, hit).Message;
        }
        else
        {
            if (PlayerRoadSync.HitsLoadedForeignWard(point, PlayerRoadSync.LocalPlayerCreatorUid(), out Vector2 wardHit))
                return RoadExtensionMessages.Blocked(RoadExtensionRefusalCode.ForeignBuildOrWard, point, wardHit).Message;
            PrewarmSnapshot(point);
        }
        onRoad = s_wanted.Marks.Count == 0 && PlayerRoadPolicy.IsOnRoad(point);
        if (onRoad) return null;
        if (RouteReaches(point)) return null;
        if (s_state == ClientPlanState.Refused && !IsRefreshingLive) return "The way to here is barred.";
        if (s_state == ClientPlanState.Ready && !IsRefreshingLive && s_shown.HasLiveTail
            && s_shown.PlannedMarks.Count == s_wanted.Marks.Count + 1
            && Vector2.Distance(s_shown.PlannedMarks[s_wanted.Marks.Count], point) <= LiveReplanMoveThreshold
            && !RouteEndReaches(point))
            return "The road ends too far from here to place a stake.";
        return "Still scouting a path. Wait a moment before placing the stake.";
    }

    /// <summary>Maximum distance between the planned road's actual end dot and a newly placed stake so the rope always ties directly to it.</summary>
    internal const float StakeEndReachMeters = RouteMarkPlaces.EndStakeReach - 0.5f;

    /// <summary>Whether the shown route's actual last dot reaches close enough to <paramref name="point"/> for the rope to tie to a stake placed there.</summary>
    internal static bool RouteEndReaches(Vector2 point)
    {
        if (s_shown.Dots.Count == 0) return false;
        Vector3 last = s_shown.Dots[s_shown.Dots.Count - 1].Position;
        return Vector2.Distance(new Vector2(last.x, last.z), point) <= StakeEndReachMeters;
    }

    /// <summary>Whether the route found ends at <paramref name="point"/>, past the stakes placed, not where the player aimed before.</summary>
    internal static bool RouteReaches(Vector2 point) =>
        s_state == ClientPlanState.Ready && s_shown.HasLiveTail && s_shown.PlannedMarks.Count == s_wanted.Marks.Count + 1
        && Vector2.Distance(s_shown.PlannedMarks[s_wanted.Marks.Count], point) <= LiveReplanMoveThreshold
        && RouteEndReaches(point);

    /// <summary>Pre-validates whether a stake can be placed at <paramref name="worldPoint"/> before <see cref="Player.TryPlacePiece"/> runs natively.</summary>
    internal static bool CanAddMark(Vector2 worldPoint, out string? immediateFeedback)
    {
        immediateFeedback = WhyNoStakeAt(worldPoint, out _);
        return immediateFeedback == null;
    }

    /// <summary>Places a stake at <paramref name="worldPoint"/>, by the end of the route shown (<see cref="WhyNoStakeAt"/>), and
    /// keeps that route as it ends: the road goes on from its own end (<see cref="PlayerRoadRoute.End"/>), not from the stake.</summary>
    public static bool AddMark(Vector2 worldPoint, out string? immediateFeedback)
    {
        EnsureSubscribed();
        immediateFeedback = WhyNoStakeAt(worldPoint, out bool startingOnRoad);
        if (immediateFeedback != null) return false;
        // The route shown is planned to where the player aimed a step or two ago: it is this stake's now.
        if (!startingOnRoad) s_shown = s_shown.WithLastMark(worldPoint);

        if (s_wanted.Marks.Count == 0) s_wanted.Mode = ModeFrom(worldPoint);

        s_wanted.Marks.Add(worldPoint);
        SaveStakesToPlayer();
        PlayerRoadSavedRoutes.Add(startingOnRoad ? null : new PlayerRoadRoute(s_shown.CoarsePath, s_shown.StairSteps));
        s_wanted.CommittedAt = null;
        s_commit.UndoLastArmedUntil = 0f;
        s_wanted.LastPlannedLiveTarget = null;
        s_wanted.LastLivePlanTime = 0f;
        s_statusBanner = string.Empty;
        // The road shown is planned, judged and priced to its end already: it is the staked road's plan, and nothing is searched for it.
        bool freeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        if (!startingOnRoad && s_shown.Outcome is { } shownOutcome && s_shown.FreeBuild == freeBuild && shownOutcome.StakedAt(s_wanted.Marks, RoadSpatialGrid.RoadNetworkVersion) is { } staked)
        {
            PlayerRoadSavedRoutes.Planned(s_wanted.Marks.Count, staked, freeBuild);
            if (ShowsStaked()) return true;
        }
        TriggerPlan(includeLiveTail: false, keepExistingPreview: s_shown.Dots.Count > 0);
        return true;
    }

    /// <summary>How a road whose first stake stands at <paramref name="first"/> is planned: from there where that is on a road, else from the nearest one.</summary>
    private static PlayerRoadMode ModeFrom(Vector2 first) =>
        PlayerRoadPolicy.IsOnRoad(first) ? PlayerRoadMode.OutwardFromRoad : PlayerRoadMode.AutoConnectToRoad;

    /// <summary>Removes the stake numbered <paramref name="stake"/> from 0 and every one after it: the road is again the one that ends at the stake before, as it was found then
    /// and is kept. Without a stake left the survey is over.</summary>
    public static bool RemoveMark(int stake)
    {
        if (IsLocked || stake < 0 || stake >= s_wanted.Marks.Count) return false;
        if (stake == 0)
        {
            Clear();
            return true;
        }
        s_wanted.Marks.RemoveRange(stake, s_wanted.Marks.Count - stake);
        SaveStakesToPlayer();
        PlayerRoadSavedRoutes.RemoveFrom(stake);
        s_wanted.ClearLiveTarget();
        ShowOrPlanStaked();
        return true;
    }

    /// <summary>What the game's Remove takes at the stake numbered <paramref name="stake"/> from 0, or at the one where the road leaves the network
    /// (<see cref="SurveyStake.RoadStart"/>): the stakes after it, itself where it is the last, or at the start of the road the whole plan.</summary>
    internal static StakeRemoval RemovalAt(int stake) =>
        IsLocked || s_wanted.Marks.Count == 0 || stake >= s_wanted.Marks.Count || stake < 0 && stake != SurveyStake.RoadStart ? StakeRemoval.None
            : stake == SurveyStake.RoadStart || stake == 0 && s_wanted.Mode == PlayerRoadMode.OutwardFromRoad ? StakeRemoval.Plan
            : stake < s_wanted.Marks.Count - 1 ? StakeRemoval.After : StakeRemoval.This;

    /// <summary>Removes as <see cref="RemovalAt"/> has it, or with <paramref name="all"/> the whole plan; how many stakes went.</summary>
    internal static int RemoveAt(int stake, bool all)
    {
        int before = s_wanted.Marks.Count;
        StakeRemoval what = all && !IsLocked && before > 0 ? StakeRemoval.Plan : RemovalAt(stake);
        if (what != StakeRemoval.None) RemoveMark(what == StakeRemoval.Plan ? 0 : what == StakeRemoval.After ? stake + 1 : stake);
        return before - s_wanted.Marks.Count;
    }

    /// <summary>The plan kept of the road through the stakes, or that it is refused; null where none is kept that holds.</summary>
    private static ClientPlanOutcome? StakedPlan =>
        PlayerRoadSavedRoutes.PlanThrough(s_wanted.Marks.Count, RoadSpatialGrid.RoadNetworkVersion, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));

    /// <summary>Shows the plan kept of the road through the stakes, and nothing is searched any more; false where none is kept that holds.</summary>
    private static bool ShowsStaked()
    {
        if (StakedPlan is not { } staked) return false;
        CancelWorker();
        StopUnfinished();
        DropLeftSearch();
        s_search.OnceIslandsKnown = null;
        s_search.AnswersDropped++;
        s_search.IsLiveRefresh = s_search.LookingForAWayRound = s_wanted.ToWhereItRests = s_wanted.StakedAsked = false;
        // One kept as refused was searched with full effort.
        if (!staked.Success) s_search.Try = PlayerRoadTry.Full;
        Show(staked);
        return true;
    }

    /// <summary>The road through the stakes alone: as it is kept, or planned, its dots shown meanwhile and what it costs following.</summary>
    private static void ShowOrPlanStaked()
    {
        if (ShowsStaked()) return;
        CancelWorker();
        StopUnfinished();
        DropLeftSearch();
        s_search.IsLiveRefresh = s_search.LookingForAWayRound = s_wanted.ToWhereItRests = false;
        s_shown = ShownRoute.PendingStaked(StakedDots(s_shown.Dots));
        s_state = ClientPlanState.Planning;
        s_statusBanner = "Scouting a path...";
        TriggerPlan(includeLiveTail: false, keepExistingPreview: true);
    }

    /// <summary>Cancels any running search and clears all pinned checkpoints, preview dots, and state.</summary>
    public static void Clear() => ClearInternal(wipeSavedStakes: true, cancelPendingYard: true);

    private static void ClearInternal(bool wipeSavedStakes, bool cancelPendingYard)
    {
        CancelWorker();
        DropLeftSearch();
        DropNearby();
        StopUnfinished();
        PlayerRoadSearchReport.ForgetLast();
        ForgetLearned();
        s_wanted.Marks.Clear();
        if (wipeSavedStakes) SaveStakesToPlayer();
        PlayerRoadSavedRoutes.RemoveFrom(0);
        s_search.LookingForAWayRound = false;
        DropShownRoute();
        s_search.IsLiveRefresh = false;
        s_wanted.StakedAsked = false;
        s_commit.PendingYardPosition = null;
        if (cancelPendingYard) RefundPendingSiteWood();
        else s_commit.PendingSiteWoodConsumed = 0;
        s_wanted.LastPlannedLiveTarget = null;
        s_wanted.LastLivePlanTime = 0f;
        s_wanted.RestAt = null;
        s_wanted.PlannedAtRest = null;
        s_wanted.RestSince = 0f;
        s_wanted.ToWhereItRests = false;
        s_wanted.CommittedAt = null;
        s_statusBanner = string.Empty;
        s_warnedOf = null;
        s_commit.UndoLastArmedUntil = 0f;
        s_commit.WaitingForLocalRollout = false;
        s_commit.PendingDoneMessage = string.Empty;
        s_state = ClientPlanState.Idle;
    }

    /// <summary>Resets all planner and snapshot caches on world unload (keeping saved stakes in <see cref="Player.m_customData"/> across logout).</summary>
    internal static void Reset()
    {
        PlayerRoadSync.AbandonPendingCommit();
        HoeRoadSurveyor.Reset();
        SurveyStake.Reset();
        RoadSuppliesSite.ClearYardMapPin();
        RoadSuppliesSite.InvalidateActivePlayerYardCache();
        s_syncedOwnYard = null;
        s_commit.PendingWoodRefundToDeliver = 0;
        ClearInternal(wipeSavedStakes: false, cancelPendingYard: false);
        try { s_search.Aimed.Cancel(); } catch { }
        try { s_search.Aimed.Dispose(); } catch { }
        s_search.Aimed = new CancellationTokenSource();
        s_wanted.RestoredStakesForWorld = null;
        s_wanted.LastFreeBuildState = null;
        PlayerRoadSavedRoutes.Clear();
        ClearLastBuilt();
        s_wanted.LiveTarget = null;
        s_snapshot = null;
        s_snapshotAsked.Forget();
        s_search.OnceIslandsKnown = null;
        s_settings.Forget();
        s_structuresRead = null;
        LetGoOfWhatWasSearched();
    }

    // ---- Stakes survive logging out (stored per world UID in Player.m_customData) ----

    private const string SavedStakesPrefix = "ProceduralRoads.Stakes.";

    private static string? StakesCustomDataKey()
    {
        if (ZNet.instance == null) return null;
        long uid = ZNet.instance.GetWorldUID();
        return uid != 0L ? SavedStakesPrefix + uid.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    private static void SaveStakesToPlayer()
    {
        Player? player = Player.m_localPlayer;
        if (player == null || player.m_customData == null || StakesCustomDataKey() is not { } key) return;
        if (s_wanted.Marks.Count == 0) player.m_customData.Remove(key);
        else player.m_customData[key] = SerializeStakes(s_wanted.Marks);
    }

    private static void TryRestoreStakesFromPlayer()
    {
        Player? player = Player.m_localPlayer;
        if (player == null || player.m_customData == null || ZNet.instance == null || !RoadLifecycleManager.HasNetwork || IsLocked) return;
        long uid = ZNet.instance.GetWorldUID();
        if (uid == 0L || s_wanted.RestoredStakesForWorld == uid) return;
        if (s_wanted.Marks.Count > 0) { s_wanted.RestoredStakesForWorld = uid; return; }
        if (HoeRoadSurveyor.HasActiveOrKnownPlayerYard(player, out _)) { s_wanted.RestoredStakesForWorld = uid; return; }
        // Wait until the iterative world ZDO scan for an active distant yard has completed before restoring saved stakes.
        if (!RoadSuppliesSite.HasCompletedYardScan(player.GetPlayerID())) return;
        s_wanted.RestoredStakesForWorld = uid;
        string key = SavedStakesPrefix + uid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!player.m_customData.TryGetValue(key, out string? raw) || string.IsNullOrWhiteSpace(raw)) return;
        List<Vector2> restored = DeserializeStakes(raw, PlayerRoadSettings.Current.Sanitized().MaxGuideMarks);
        if (restored.Count == 0) { player.m_customData.Remove(key); return; }
        EnsureSubscribed();
        s_wanted.Marks.AddRange(restored);
        s_wanted.Mode = ModeFrom(s_wanted.Marks[0]);
        for (int i = 0; i < s_wanted.Marks.Count; i++) PlayerRoadSavedRoutes.Add(null);
        ShowOrPlanStaked();
    }

    /// <summary>Restores the player's survey stakes after self-undoing a road built without a Road Yard (e.g. Free Build).</summary>
    internal static void RestoreStakesFromUndo(IReadOnlyList<Vector2>? marks)
    {
        if (marks == null || marks.Count == 0) return;
        ClearInternal(wipeSavedStakes: false, cancelPendingYard: false);
        EnsureSubscribed();
        int max = PlayerRoadSettings.Current.Sanitized().MaxGuideMarks;
        int count = Math.Min(marks.Count, max);
        for (int i = 0; i < count; i++)
        {
            s_wanted.Marks.Add(marks[i]);
            PlayerRoadSavedRoutes.Add(null);
        }
        s_wanted.Mode = ModeFrom(s_wanted.Marks[0]);
        SaveStakesToPlayer();
        ShowOrPlanStaked();
    }

    /// <summary>The ground a survey's searches read and what they remember together (<see cref="IslandMemos"/>) go, once, as it ends.</summary>
    private static void LetGoOfWhatWasSearched()
    {
        BiomeBlendedHeight.LetGoOfGround();
        if (s_search.Searched) IslandMemos.End(0);
        s_search.Searched = false;
    }

    /// <summary>Asks the server for the ready road shown: either to build the slim Road Site at <paramref name="yardAt"/> (the last stake), or with null to build a free road directly.</summary>
    internal static bool ConfirmCommit(Vector2? yardAt, out string feedback, int woodConsumed = 0)
    {
        IReadOnlyList<Vector2> commitMarks = s_shown.PlannedMarks.Count > 0 ? s_shown.PlannedMarks : s_wanted.Marks;
        if (s_state != ClientPlanState.Ready || s_shown.CoarsePath.Count < 2 || commitMarks.Count == 0)
        {
            feedback = s_shown.Refusal?.Message ?? NoRouteReady;
            return false;
        }
        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled)
        {
            feedback = RoadExtensionMessages.Disabled().Message;
            return false;
        }
        ClientPlanOutcome? asked = s_shown.Outcome;
        bool useConstructionYard = yardAt.HasValue;
        s_commit.PendingYardPosition = yardAt;
        s_commit.PendingSiteWoodConsumed = woodConsumed;

        PlayerRoadMode commitMode = s_wanted.Marks.Count == 0 ? PlayerRoadMode.AutoConnectToRoad : s_wanted.Mode;
        Vector2 committedTip = commitMarks[commitMarks.Count - 1];
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = PlayerRoadSync.LocalPlayerId(),
            PeerId = ZNet.instance != null ? ZNet.GetUID() : 0L,
            NetworkVersion = s_wanted.PlannedNetworkVersion,
            Mode = commitMode,
            AnchorPoint = commitMarks[0],
            GuideMarks = new List<Vector2>(commitMarks),
            CoarsePath = new List<Vector2>(s_shown.CoarsePath),
            StairSteps = new List<(Vector2 from, Vector2 to)>(s_shown.StairSteps),
            UseConstructionYard = useConstructionYard,
            ConfirmOwnZones = IsConfirmOwnZonesArmed,
            YardPosition = yardAt,
            YardZdoId = ZDOID.None,
        };

        CancelWorker();
        s_search.IsLiveRefresh = false;
        s_commit.AskedServerAt = Time.unscaledTime;
        s_commit.ServerWaits = false;
        s_state = ClientPlanState.Submitting;
        s_statusBanner = useConstructionYard ? "Setting up Road Supplies..." : "Laying the road...";
        feedback = s_statusBanner;

        PlayerRoadSync.SubmitCommit(req, resp =>
        {
            s_commit.PendingYardPosition = null;
            if (resp.Accepted)
            {
                if (resp.ConstructionYardPlaced)
                {
                    s_commit.PendingSiteWoodConsumed = 0;
                    if (yardAt is Vector2 placed) SetSyncedOwnYard(placed);
                }
                else
                {
                    RefundPendingSiteWood();
                }
                ForgetLearned();
                s_wanted.CommittedAt = committedTip;
                s_statusBanner = resp.Message;
                s_wanted.Marks.Clear();
                SaveStakesToPlayer();
                PlayerRoadSavedRoutes.Clear();
                s_wanted.LastPlannedLiveTarget = null;
                s_warnedOf = null;
                if (!resp.ConstructionYardPlaced)
                    NotifyRoadBuilt();
                if (!resp.ConstructionYardPlaced && ManualRoadApplication.Active)
                {
                    // Keep committed gold dots visible and inputs locked until staggered terrain rollout finishes.
                    s_shown = s_shown.KeepingDotsOnly();
                    s_commit.WaitingForLocalRollout = true;
                    s_commit.PendingDoneMessage = resp.Message;
                    s_state = ClientPlanState.Submitting;
                }
                else
                {
                    s_commit.WaitingForLocalRollout = false;
                    s_state = ClientPlanState.Committed;
                    DropShownRoute();
                    Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(resp.Message));
                }
            }
            else
            {
                RefundPendingSiteWood();
                s_shown = s_shown with { Refusal = resp.Refusal };
                s_statusBanner = resp.Message;
                s_wanted.LastPlannedLiveTarget = s_wanted.LiveTarget;
                if (resp.RefusalCode == RoadExtensionRefusalCode.OwnBuildConfirmation)
                {
                    s_warnedOf = asked;
                    s_state = ClientPlanState.Ready;
                }
                else if (resp.RefusalCode == RoadExtensionRefusalCode.NetworkChanged)
                {
                    s_snapshot = null;
                    s_snapshotAsked.Forget();
                    s_shown = s_shown with { Refusal = null };
                    s_state = ClientPlanState.RequestingSnapshot;
                    TriggerPlan(includeLiveTail: s_wanted.LiveTarget.HasValue && HoeRoadSurveyor.IsSurveyModeActive, keepExistingPreview: s_shown.Dots.Count > 0);
                }
                else if (RoadExtensionMessages.IsNotOfTheRoad(resp.RefusalCode))
                {
                    s_shown = s_shown with { Refusal = null };
                    s_state = ClientPlanState.Ready;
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

    /// <summary>What was asked of the server waits (<see cref="PendingCommit.ServerWaits"/>).</summary>
    internal static void ServerWaits()
    {
        s_commit.ServerWaits = true;
        s_statusBanner = WaitsForIslands;
    }

    /// <summary>Called once per frame from <see cref="ProceduralRoadsPlugin.Update"/> to harvest completed background plans.</summary>
    internal static void Tick()
    {
        TryDeliverPendingWoodRefund();
        TryRestoreStakesFromPlayer();
        RoadSuppliesSite.SyncYardMapPin(Player.m_localPlayer);
        if (s_commit.UndoLastArmedUntil > 0f && Time.unscaledTime >= s_commit.UndoLastArmedUntil)
            s_commit.UndoLastArmedUntil = 0f;

        bool building = s_state == ClientPlanState.Submitting && !s_commit.WaitingForLocalRollout;
        if ((building || s_commit.UndoLastInFlight) && !s_commit.ServerWaits && Time.unscaledTime - s_commit.AskedServerAt >= ServerAnswerSeconds)
        {
            s_commit.UndoLastInFlight = false;
            // Do not auto-refund Wood on timeout: the server may still have finished spawning the Road Yard.
            s_statusBanner = building
                ? (s_commit.PendingYardPosition.HasValue
                    ? "No answer from the server yet. Check whether your Road Supplies appeared before trying again."
                    : "No answer from the server. Try again.")
                : "No answer from the server. See whether the road still stands before you try again.";
            if (building)
            {
                PlayerRoadSync.AbandonPendingCommit();
                s_commit.PendingYardPosition = null;
                s_commit.PendingSiteWoodConsumed = 0;
                s_state = ClientPlanState.Ready;
            }
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(s_statusBanner));
            return;
        }

        if (s_commit.WaitingForLocalRollout && !ManualRoadApplication.Active)
        {
            s_commit.WaitingForLocalRollout = false;
            s_state = ClientPlanState.Committed;
            DropShownRoute();
            if (!string.IsNullOrEmpty(s_commit.PendingDoneMessage))
            {
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, WrapCenterMessage(s_commit.PendingDoneMessage));
                s_commit.PendingDoneMessage = string.Empty;
            }
        }

        // Re-evaluate cost, length limits, and Construction Yard requirement immediately when other settings are in force or Free Build
        // (nocost) is toggled (and auto-heal any stale Free cost left over from a prior Free Build state or hot-reload). The stakes stay.
        // A road being built is judged by the server; what is shown after it, by the settings then in force.
        bool otherSettings = !IsLocked && s_settings.Changed(Time.unscaledTime);
        if (otherSettings)
        {
            ForgetLearned();
            PlayerRoadSavedRoutes.ForgetPlans();
        }
        bool curFreeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        bool staleFreeCost = IsFreeNoMore(s_shown.Cost is { IsFree: true }, s_shown.LengthMeters, curFreeBuild, PlayerRoadSettings.Current.CostMultiplier,
            s_search.Worker != null, s_settings.Resting, s_snapshotAsked.Awaits || s_search.OnceIslandsKnown != null);
        if ((s_wanted.LastFreeBuildState.HasValue && s_wanted.LastFreeBuildState.Value != curFreeBuild) || staleFreeCost || otherSettings)
        {
            s_wanted.LastFreeBuildState = curFreeBuild;
            // Judged and priced by what no longer holds.
            DropLeftSearch();
            DropNearby();
            if (!IsLocked && PlansAgain(s_state, s_wanted.Marks.Count, s_shown.Dots.Count > 0))
            {
                s_wanted.LastPlannedLiveTarget = null;
                // By other settings the road shown may not do: it is not called clear until it is judged.
                TriggerPlan(includeLiveTail: ToTheAim(), keepExistingPreview: !otherSettings && s_shown.Dots.Count > 0);
            }
        }
        else
        {
            s_wanted.LastFreeBuildState = curFreeBuild;
        }

        s_snapshotAsked.Tick(Time.unscaledTime);
        if (s_search.OnceIslandsKnown is var (tail, keep, search) && WorldGenerator.instance != null && ManualRoads.IslandsKnown(RoadRules.OfNetwork))
            TriggerPlan(tail && HoeRoadSurveyor.IsSurveyModeActive, keep, search);
        TickLeftSearch();
        TickNearby();
        TickEarly();
        TickBetter();
        if (s_search.Worker == null || !s_search.Worker.IsCompleted) return;
        Task<ClientPlanOutcome> done = s_search.Worker;
        s_search.Worker = null;
        s_search.IsLiveRefresh = false;
        bool lookedForBetter = s_search.Try == PlayerRoadTry.Better, toWhereItRests = s_wanted.ToWhereItRests;
        if (s_search.IsFresh) s_search.FreshSeconds = Time.unscaledTime - s_search.StartedAt;

        if (done.IsCanceled) return;
        if (s_wanted.Marks.Count == 0 && !HoeRoadSurveyor.IsSurveyModeActive)
        {
            ClearLiveOnly();
            return;
        }
        if (done.IsFaulted)
        {
            Exception? baseEx = done.Exception?.GetBaseException();
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadClientPlanner] Background plan faulted: {baseEx}");
            if (lookedForBetter || toWhereItRests) return;
            Vector2 refPt = s_wanted.Marks.Count > 0 ? s_wanted.Marks[0] : (s_wanted.LiveTarget ?? Vector2.zero);
            PlannerRefusalKind kind = baseEx is RoadRefusalException rre ? rre.Kind : PlannerRefusalKind.Unknown;
            RefuseWithoutARoute(RoadExtensionMessages.TranslatePlannerRefusal(kind, null, refPt, rawDetail: baseEx?.Message));
            s_search.LookingForAWayRound = false;
            return;
        }

        ClientPlanOutcome outcome = done.Result;
        StopUnfinished();
        s_search.Unfinished = outcome.Unfinished;
        if (outcome.NetworkVersion != RoadSpatialGrid.RoadNetworkVersion && (s_wanted.Marks.Count > 0 || s_wanted.LiveTarget.HasValue))
        {
            // Network moved while our client thread planned; re-request snapshot & re-plan.
            ForgetLearned();
            PlayerRoadSavedRoutes.ForgetFound();
            s_snapshot = null;
            s_snapshotAsked.Forget();
            s_state = ClientPlanState.RequestingSnapshot;
            TriggerPlan(includeLiveTail: outcome.HasLiveTail && HoeRoadSurveyor.IsSurveyModeActive, keepExistingPreview: false);
            return;
        }

        s_wanted.PlannedNetworkVersion = outcome.NetworkVersion;
        // The road shown ends a step from where the player's aim rests: it stays where none is found to the very spot.
        if (toWhereItRests && !outcome.Success)
        {
            StopUnfinished();
            if (s_shown.PlannedMarks.Count > 0) s_wanted.LastPlannedLiveTarget = s_shown.PlannedMarks[s_shown.PlannedMarks.Count - 1];
            return;
        }
        if (lookedForBetter)
        {
            ShowIfBetter(outcome);
            return;
        }
        bool sameAim = s_search.LookedFrom.HasValue == outcome.HasLiveTail
            && (!s_search.LookedFrom.HasValue || Vector2.Distance(s_search.LookedFrom.Value, outcome.PlannedMarks[outcome.PlannedMarks.Count - 1]) < LiveReplanMoveThreshold);
        if (!outcome.Success && s_search.LookingForAWayRound && sameAim)
        {
            // Another way round failed too: the first refusal, of the most direct road, stays shown while the player aims there.
            LookOnOrGiveUp(outcome.HasLiveTail);
            return;
        }
        Show(outcome);
        if (!outcome.Success)
        {
            s_search.LookedFrom = outcome.HasLiveTail ? outcome.PlannedMarks[outcome.PlannedMarks.Count - 1] : null;
            LookOnOrGiveUp(outcome.HasLiveTail);
        }
        else
        {
            s_search.LookingForAWayRound = false;
            if (!outcome.HasLiveTail) PlayerRoadSavedRoutes.Planned(s_wanted.Marks.Count, outcome, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));
            else PlayerRoadSavedRoutes.Found(outcome, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));
            if (outcome.HasLiveTail) s_search.BetterAt = Time.unscaledTime + BetterAfterSeconds;
        }
    }

    /// <summary>The first road of a search with full effort, found on the finer grid, is shown while its other ways go on: from here on it is a
    /// search for a better one, and a stake, a yard or a build ends it as any (<see cref="TickBetter"/>).</summary>
    private static void TickEarly()
    {
        if (s_search.Early is not var (search, road)) return;
        s_search.Early = null;
        // The network moved since: its end says so, and the road is planned again.
        if (s_search.Try != PlayerRoadTry.Full || s_search.Cancel == null || s_search.Cancel.Token != search || road.NetworkVersion != RoadSpatialGrid.RoadNetworkVersion) return;
        s_wanted.PlannedNetworkVersion = road.NetworkVersion;
        Show(road);
        s_search.LookingForAWayRound = false;
        PlayerRoadSavedRoutes.Found(road, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));
        s_search.Try = PlayerRoadTry.Better;
    }

    /// <summary>
    /// The road shown to the player's aim is the first found: held there a moment, the ways go on for a while and the best road they find
    /// takes its place, twice at most (the best so far, and the best). By itself, and only the stretch past the last stake: a stake
    /// settles the road as it is shown, and a stake aimed at or a build begun holds it.
    /// </summary>
    private static void TickBetter()
    {
        if (s_search.BetterAt is float at && Time.unscaledTime >= at && s_search.Worker == null)
        {
            s_search.BetterAt = null;
            if (MayChange) TriggerPlan(includeLiveTail: true, keepExistingPreview: true, PlayerRoadTry.Better);
        }
        if (s_search.BetterSoFar is not var (search, road)) return;
        s_search.BetterSoFar = null;
        if (s_search.Cancel != null && s_search.Cancel.Token == search) ShowIfBetter(road);
    }

    /// <summary>Whether the road shown may give way to a better one (<see cref="TickBetter"/>).</summary>
    private static bool MayChange => s_state == ClientPlanState.Ready && s_shown.HasLiveTail && !IsConfirmOwnZonesArmed
        && s_wanted.LiveTarget.HasValue && HoeRoadSurveyor.IsSurveyModeActive;

    /// <summary>Shows a road found after the one shown, where it is better (PlayerRoadCost.IsBetter), wherever between the two aims it ends.</summary>
    private static void ShowIfBetter(ClientPlanOutcome road)
    {
        if (!road.Success || !road.HasLiveTail || !MayChange || s_shown.PlannedMarks.Count == 0 || s_shown.Cost is not { } shown) return;
        float off = Vector2.Distance(road.PlannedMarks[road.PlannedMarks.Count - 1], s_shown.PlannedMarks[s_shown.PlannedMarks.Count - 1]);
        if (!PlayerRoadCost.IsBetter(road.RankedMeters + off, road.Cost!.Effort, s_shown.RankedMeters, shown.Effort)) return;
        string note = RoadExtensionMessages.BetterWay(road.Cost, road.LengthMeters, shown, s_shown.LengthMeters);
        Show(road, note);
        PlayerRoadSavedRoutes.Found(road, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));
    }

    private static void Show(ClientPlanOutcome outcome, string betterNote = "")
    {
        ClientPlanOutcome? staked = outcome.LeavesStaked ? StakedPlan : null;
        List<PreviewDot> dots = DotsShown(outcome, staked, s_shown.Dots);
        var rocks = ((staked ?? outcome).Clearances, (staked ?? outcome).Zones);
        s_shown = ShownRoute.From(outcome, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer), dots, rocks, betterNote);
        // Where this road was planned to, which a staircase laid on from the search before has from there: aimed further off since, it is planned again.
        if (outcome.HasLiveTail && s_shown.PlannedMarks.Count > 0) s_wanted.LastPlannedLiveTarget = s_shown.PlannedMarks[s_shown.PlannedMarks.Count - 1];
        s_state = outcome.Success ? ClientPlanState.Ready : ClientPlanState.Refused;
        s_statusBanner = outcome.Success
            ? $"The way is clear: {outcome.LengthMeters:F0} m"
            : (outcome.Refusal?.Message ?? "No road can go here.");
    }

    /// <summary>Whether a plan started now goes on to the player's aim. It is the one planned to then: <see cref="UpdateLiveTarget"/> asks for
    /// no second one until the aim moves on. The road through the stakes goes first, while that is asked for.</summary>
    private static bool ToTheAim()
    {
        if (StakedOwed || !s_wanted.LiveTarget.HasValue || !HoeRoadSurveyor.IsSurveyModeActive) return false;
        s_wanted.LastPlannedLiveTarget = s_wanted.LiveTarget;
        s_wanted.LastLivePlanTime = Time.unscaledTime;
        return true;
    }

    /// <summary>After a refusal: a quick plan's road is searched again with full effort (<see cref="PlayerRoadTry"/>), the player
    /// waiting or not. That one refused too, there is no way, and what the plans learned is forgotten: a spot refused on one road
    /// may do on the next.</summary>
    private static void LookOnOrGiveUp(bool withLiveTail)
    {
        ForgetLearned();
        if (s_search.Try != PlayerRoadTry.Quick)
        {
            s_search.LookingForAWayRound = false;
            // That there is no road through the stakes is kept as a road would be; what will pass by itself is asked again.
            if (!withLiveTail && s_shown.Outcome is { Success: false, HasLiveTail: false, Refusal: { } why } refused && !RoadExtensionMessages.IsNotOfTheRoad(why.Code))
                PlayerRoadSavedRoutes.Planned(s_wanted.Marks.Count, refused, s_shown.FreeBuild);
            return;
        }
        TriggerPlan(includeLiveTail: withLiveTail && ToTheAim(), keepExistingPreview: true, PlayerRoadTry.Full);
        s_search.LookingForAWayRound = true;
    }

    private static List<Vector2> BuildEffectiveMarks(bool includeLiveTail, out int pinnedCount, out PlayerRoadMode mode)
    {
        pinnedCount = s_wanted.Marks.Count;
        mode = s_wanted.Marks.Count == 0 ? PlayerRoadMode.AutoConnectToRoad : s_wanted.Mode;
        var list = new List<Vector2>(s_wanted.Marks.Count + 1);
        list.AddRange(s_wanted.Marks);
        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (includeLiveTail && s_wanted.LiveTarget.HasValue && list.Count < settings.MaxGuideMarks)
        {
            Vector2 live = s_wanted.LiveTarget.Value;
            if (!TooCloseToLastStake(live))
                list.Add(live);
        }
        return list;
    }

    /// <summary>How long a cached snapshot is reused before a fresh survey (with no stakes placed yet) asks the server for a fresh one
    /// so newly placed or demolished foreign buildings/zones are reflected promptly even when the road network version has not changed.</summary>
    private const float SnapshotFreshSeconds = 15f;

    private static bool SnapshotFresh(PlayerRoadSnapshot? snap) =>
        snap != null && (s_wanted.Marks.Count > 0 || Time.unscaledTime - snap.ReceivedAtUnscaled < SnapshotFreshSeconds);

    private static void PrewarmSnapshot(Vector2 center)
    {
        int curVersion = RoadSpatialGrid.RoadNetworkVersion;
        bool valid = SnapshotFresh(s_snapshot) && s_snapshot!.Holds(curVersion) && s_snapshot.Covers(center, 64f);
        if (valid) return;
        RequestSnapshot(center, then: null);
    }

    /// <summary>Asks the server for the area's snapshot, and again while no answer comes; another place asked for meanwhile takes its turn.</summary>
    private static void RequestSnapshot(Vector2 center, Action<PlayerRoadSnapshot>? then)
    {
        void Ask() => PlayerRoadSync.RequestSnapshot(center, PlayerRoadSnapshot.MaxAllowedRadius(PlayerRoadSettings.Current), snap =>
        {
            s_snapshotAsked.Answered();
            snap.ReceivedAtUnscaled = Time.unscaledTime;
            s_snapshot = snap;
            then?.Invoke(snap);
        });
        s_snapshotAsked.Ask(Ask, Time.unscaledTime);
    }

    private static void TriggerPlan(bool includeLiveTail, bool keepExistingPreview, PlayerRoadTry search = PlayerRoadTry.Quick)
    {
        CancelWorker();
        s_search.OnceIslandsKnown = null;
        s_search.LookingForAWayRound = false;
        s_wanted.ToWhereItRests = false;
        s_search.Try = search;
        s_wanted.StakedAsked = !includeLiveTail && s_wanted.Marks.Count > 0;
        List<Vector2> effectiveMarks = BuildEffectiveMarks(includeLiveTail, out int pinnedCount, out PlayerRoadMode mode);
        if (effectiveMarks.Count == 0) { s_state = ClientPlanState.Idle; return; }

        // In OutwardFromRoad mode, a single mark on the road only anchors the start; wait for player to walk outward or pin a 2nd mark.
        if (mode == PlayerRoadMode.OutwardFromRoad && effectiveMarks.Count < 2)
        {
            s_wanted.StakedAsked = false;
            DropShownRoute();
            s_state = ClientPlanState.Idle;
            s_statusBanner = "The new road starts here. Walk on to scout its path.";
            PrewarmSnapshot(effectiveMarks[0]);
            return;
        }

        int curVersion = RoadSpatialGrid.RoadNetworkVersion;
        Island? curIsland = null;
        if (WorldGenerator.instance != null && !PlayerRoadPolicy.TryFindIslandNear(RoadRules.OfNetwork, effectiveMarks[0], out curIsland))
        {
            // Planned as soon as the islands are known (Tick).
            if (!keepExistingPreview)
            {
                s_state = ClientPlanState.RequestingSnapshot;
                s_statusBanner = "Surveying the land...";
            }
            s_search.OnceIslandsKnown = (includeLiveTail, keepExistingPreview, search);
            return;
        }
        string curIslandKey = PlayerRoadLedger.IslandKeyOf(curIsland);
        bool snapshotValid = SnapshotFresh(s_snapshot)
            && s_snapshot!.Holds(curVersion)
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
            RefuseWithoutARoute(RoadExtensionMessages.NoNetworkOnIsland(effectiveMarks[0]));
            return;
        }

        if (TryRefuseBlockedMarksSynchronously(s_snapshot!, effectiveMarks)) return;

        StartBackgroundPlan(s_snapshot!, effectiveMarks, pinnedCount, mode, keepExistingPreview);
    }

    /// <summary>Refuses marks already blocked by POI circles, foreign wards, or foreign-build zone halos synchronously on the main thread (0 ms, no Planning state flip or worker churn).</summary>
    private static bool TryRefuseBlockedMarksSynchronously(PlayerRoadSnapshot snap, List<Vector2> marks)
    {
        PlayerRoadSync.WithLoadedWards(snap, PlayerRoadSync.LocalPlayerCreatorUid());
        float margin = RoadSpatialGrid.ZoneReach(RoadConstants.RoadWidth);
        for (int i = 0; i < marks.Count; i++)
        {
            if (snap.BlocksPointWithMargin(marks[i], margin, out RoadExtensionRefusalCode blocked, out Vector2? hit))
            {
                CancelWorker();
                StopUnfinished();
                s_search.IsLiveRefresh = false;
                RefuseWithoutARoute(RoadExtensionMessages.Blocked(blocked, marks[0], hit));
                return true;
            }
        }
        return false;
    }

    private static void RequestSnapshotAndPlan(Vector2 center, bool includeLiveTail, bool keepExistingPreview)
    {
        int dropped = s_search.AnswersDropped;
        RequestSnapshot(center, snap =>
        {
            if (IsLocked || dropped != s_search.AnswersDropped) return;
            List<Vector2> latestMarks = BuildEffectiveMarks(includeLiveTail && !s_wanted.StakedAsked && HoeRoadSurveyor.IsSurveyModeActive, out int pinnedCount, out PlayerRoadMode mode);
            if (latestMarks.Count == 0) return;
            if (mode == PlayerRoadMode.OutwardFromRoad && latestMarks.Count < 2) return;
            // Remote server clamps snapshots to the peer's position: if saved stakes are outside the clamped snapshot, do not plan without keep-outs.
            if (!latestMarks.All(m => snap.Covers(m, 32f)))
            {
                s_state = ClientPlanState.Idle;
                s_statusBanner = "Move closer to your saved stakes to resume planning.";
                return;
            }
            if (!snap.IslandHasNetwork)
            {
                RefuseWithoutARoute(RoadExtensionMessages.NoNetworkOnIsland(latestMarks[0]));
                return;
            }
            if (TryRefuseBlockedMarksSynchronously(snap, latestMarks)) return;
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
        WorldGenerator? world = WorldGenerator.instance;
        if (world == null || !RoadLifecycleManager.HasNetwork)
        {
            RefuseWithoutARoute(RoadExtensionMessages.NetworkNotReady());
            return;
        }

        RoadRules rules = RoadRules.OfNetwork;
        int netVersion = RoadSpatialGrid.RoadNetworkVersion;
        string playerId = PlayerRoadSync.LocalPlayerId();
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Island? island = PlayerRoadPolicy.FindIslandNear(rules, marksCopy[0]);
        var cts = new CancellationTokenSource();
        s_search.Cancel = cts;
        s_search.IsLiveRefresh = keepExistingPreview;
        if (!keepExistingPreview)
        {
            s_state = ClientPlanState.Planning;
            s_statusBanner = "Scouting a path...";
        }

        bool freeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        CancellationToken ct = cts.Token;
        PlayerRoadRoute? saved = pinnedCount == s_wanted.Marks.Count ? PlayerRoadSavedRoutes.Through(pinnedCount) : null;
        // On from a road found before, once one searched afresh keeps the player waiting: it does further from the roads.
        PlayerRoadRoute? onward = s_search.Try == PlayerRoadTry.Quick && marksCopy.Count == pinnedCount + 1 && pinnedCount == s_wanted.Marks.Count
            && s_search.FreshSeconds > LiveReplanMinIntervalSeconds
            ? PlayerRoadSavedRoutes.Toward(marksCopy[pinnedCount], pinnedCount, LiveTailMinDistance)
            : null;
        // The location index is built here where it is not yet: it loads prefabs, which only this thread may.
        RoadLocationProtection.Prime();
        PlayerRoadSync.WithLoadedWards(snapshot, PlayerRoadSync.LocalPlayerCreatorUid());
        PlayerRoadTry search = s_search.Try;
        (float, float) shown = (s_shown.RankedMeters, s_shown.Cost?.Effort ?? 0f);
        s_search.Aimed.Dispose();
        s_search.Aimed = new CancellationTokenSource();
        CancellationToken aimed = s_search.Aimed.Token;
        s_search.StartedAt = Time.unscaledTime;
        s_search.IsFresh = onward == null && search != PlayerRoadTry.Better;
        // The staircases the quick search left at work go on in the search with full effort, for as long as it runs.
        UnfinishedWay? unfinished = s_search.Unfinished;
        s_search.Unfinished = null;
        if (search != PlayerRoadTry.Full) unfinished?.Stop();
        s_search.Searched = true;
        s_search.Worker = RoadParallel.BehindTheGame(
            () => RunClientPlan(world, rules, snapshot, island, marksCopy, mode, netVersion, playerId, nowUnix, ct, pinnedCount, freeBuild, saved, onward, search,
                handsOn: true, unfinished: search == PlayerRoadTry.Full ? unfinished : null, shown: shown,
                soFar: road => s_search.BetterSoFar = Tuple.Create(ct, road), aimed: aimed, early: road => s_search.Early = Tuple.Create(ct, road)),
            ct);
    }

    /// <summary>A long search the player moved on from ends by itself while they stay within this of where it goes: the road it finds is
    /// one to go on from (PlayerRoadSavedRoutes).</summary>
    private const float LeftSearchReach = 40f;

    private static void LeaveSearching(Vector2 aim)
    {
        if (s_search.Worker == null || s_search.Cancel == null) return;
        DropLeftSearch();
        s_search.Aimed.Cancel();
        s_search.Left = (s_search.Worker, s_search.Cancel, aim, s_wanted.Marks.Count, RoadSpatialGrid.RoadNetworkVersion);
        s_search.Worker = null;
        s_search.Cancel = null;
    }

    private static void DropLeftSearch()
    {
        if (s_search.Left is not { } left) return;
        s_search.Left = null;
        left.stop.Cancel();
        left.stop.Dispose();
    }

    /// <summary>The search left behind: dropped once its road could not be gone on from, else the road it found kept, and the way to where
    /// the player aims now searched again from it where none is shown.</summary>
    private static void TickLeftSearch()
    {
        if (s_search.Left is not { } left) return;
        if (left.stakes != s_wanted.Marks.Count || left.version != RoadSpatialGrid.RoadNetworkVersion || IsLocked
            || s_wanted.LiveTarget is not Vector2 aim || Vector2.Distance(aim, left.aim) >= LeftSearchReach)
        {
            DropLeftSearch();
            return;
        }
        if (!left.work.IsCompleted) return;
        s_search.Left = null;
        left.stop.Dispose();
        if (left.work.IsFaulted || left.work.IsCanceled || left.work.Result is not { Success: true } found) return;
        PlayerRoadSavedRoutes.Found(found, PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer));
        if (RouteReaches(aim)) return;
        s_wanted.LastPlannedLiveTarget = aim;
        s_wanted.LastLivePlanTime = Time.unscaledTime;
        TriggerPlan(includeLiveTail: true, keepExistingPreview: s_shown.Dots.Count > 0);
    }

    private static void StopUnfinished()
    {
        s_search.Unfinished?.Stop();
        s_search.Unfinished = null;
    }

    /// <summary>The world whose structures were read for a survey (<see cref="ReadStructuresOnce"/>).</summary>
    private static WorldGenerator? s_structuresRead;

    /// <summary>As a survey begins: the structures the roads have are read behind the game, or the first road planned on stairs or over a
    /// bridge waits for all of them.</summary>
    private static void ReadStructuresOnce()
    {
        WorldGenerator? world = WorldGenerator.instance;
        if (world == null || ReferenceEquals(world, s_structuresRead) || !RoadLifecycleManager.HasNetwork) return;
        s_structuresRead = world;
        RoadRules rules = PlayerRoadVerifier.PlayersRules(RoadRules.OfNetwork, PlayerRoadSettings.Weathered);
        RoadLocationProtection.Prime();
        RoadParallel.BehindTheGame(() =>
        {
            BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
            try
            {
                return RoadNetworkGenerator.GenerationScratch.ForWorker(() => { StairKeepOut.ReadStructures(world, rules); return true; });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadClientPlanner] The structures were not read ahead: {ex.Message}");
                return false;
            }
            finally { BiomeBlendedHeight.EndHeights(heights); }
        }, CancellationToken.None);
    }

    private static void CancelWorker()
    {
        s_search.BetterAt = null;
        s_search.BetterSoFar = null;
        s_search.Early = null;
        if (s_search.Worker is { Status: TaskStatus.RanToCompletion }) s_search.Worker.Result.Unfinished?.Stop();
        if (s_search.Worker != null && s_search.IsFresh)
            s_search.FreshSeconds = Mathf.Max(s_search.FreshSeconds, Time.unscaledTime - s_search.StartedAt);
        if (s_search.Cancel != null)
        {
            try { s_search.Cancel.Cancel(); } catch { }
            s_search.Cancel.Dispose();
            s_search.Cancel = null;
        }
        s_search.Worker = null;
    }

#if DEBUG
    // ── Dev / screenshot helpers (compiled out of released builds) ──

    internal static string DevPlanRoute(float x1, float z1, float x2, float z2)
    {
        if (Console.instance == null || !Console.instance.IsCheatsEnabled())
            return "Requires devcommands.";
        Clear();
        EnsureSubscribed();
        s_wanted.Mode = PlayerRoadMode.OutwardFromRoad;
        s_wanted.Marks.Add(new Vector2(x1, z1));
        s_wanted.Marks.Add(new Vector2(x2, z2));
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
        RoadSuppliesComponent? best = null;
        float bestDist = float.MaxValue;
        foreach (RoadSuppliesComponent yd in UnityEngine.Object.FindObjectsByType<RoadSuppliesComponent>(FindObjectsSortMode.None))
        {
            if (yd == null) continue;
            float d = Vector3.Distance(p.transform.position, yd.transform.position);
            if (d < bestDist) { bestDist = d; best = yd; }
        }
        if (best == null) return "No Road Construction Yard loaded nearby.";
        Container? c = best.GetComponentInChildren<Container>();
        ZNetView? nview = best.GetComponent<ZNetView>();
        if (c == null || nview == null || !nview.IsValid()) return "Road Construction Yard container invalid.";
        Dictionary<string, int> req = RoadSuppliesSite.DecodeDict(nview.GetZDO().GetString(RoadSuppliesSite.RequiredHash, string.Empty));
        Inventory? inv = c.GetInventory();
        if (inv == null) return "Road Construction Yard inventory null.";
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
        RoadSuppliesComponent? best = null;
        float bestDist = float.MaxValue;
        foreach (RoadSuppliesComponent yd in UnityEngine.Object.FindObjectsByType<RoadSuppliesComponent>(FindObjectsSortMode.None))
        {
            if (yd == null) continue;
            float d = Vector3.Distance(p.transform.position, yd.transform.position);
            if (d < bestDist) { bestDist = d; best = yd; }
        }
        if (best == null) return "No Road Construction Yard loaded nearby.";
        Container? c = best.GetComponentInChildren<Container>();
        if (c == null) return "No Container on yard.";
        c.Interact(p, false, false);
        return "Opened nearest Road Construction Yard UI.";
    }
#endif
}
