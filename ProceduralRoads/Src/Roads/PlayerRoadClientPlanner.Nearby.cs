using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The places near a refused spot that a road does go to (<see cref="NearbySpots"/>), looked for beside the search that goes on for the spot itself.</summary>
public static partial class PlayerRoadClientPlanner
{
    private sealed class NearbySearch
    {
        internal Vector2 Spot;
        internal int Stakes, Version;
        internal bool FreeBuild;
        /// <summary>Which of <see cref="NearbySpots.Away"/> is looked at.</summary>
        internal int Ring;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly ConcurrentQueue<ClientPlanOutcome> Came = new();
        internal readonly List<Vector2> Found = new();
        internal Task[] Work = Array.Empty<Task>();
    }

    private const int NearbyThreads = 2;
    private static readonly IReadOnlyList<Vector2> s_noSpots = Array.Empty<Vector2>();
    private static NearbySearch? s_nearby;

    /// <summary>The places to mark, near one the player aims at in vain; none once a road is shown.</summary>
    internal static IReadOnlyList<Vector2> NearbyFound =>
        s_nearby is { } near && !IsLocked && s_state is not (ClientPlanState.Ready or ClientPlanState.Committed) ? near.Found : s_noSpots;

    private static void DropNearby()
    {
        if (s_nearby is not { } near) return;
        s_nearby = null;
        try { near.Stop.Cancel(); } catch (ObjectDisposedException) { }
        Task[] work = near.Work;
        if (work.Length == 0)
        {
            near.Stop.Dispose();
        }
        else
        {
            Task.WhenAll(work).ContinueWith(_ => near.Stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>Each frame: what was found is kept, so the road there is shown as soon as the player aims at it, and once a spot is refused and the aim rests there, the places about it are looked at.</summary>
    private static void TickNearby()
    {
        bool freeBuild = PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer);
        if (s_nearby is { } near)
        {
            if (near.Stakes != s_wanted.Marks.Count || near.Version != RoadSpatialGrid.RoadNetworkVersion || near.FreeBuild != freeBuild || IsLocked || !HoeRoadSurveyor.IsSurveyModeActive
                || s_wanted.LiveTarget is not Vector2 aimed || Vector2.Distance(aimed, near.Spot) > NearbySpots.KeptWithin)
            {
                DropNearby();
            }
            else
            {
                while (near.Found.Count < NearbySpots.Most && near.Came.TryDequeue(out ClientPlanOutcome road))
                {
                    near.Found.Add(road.PlannedMarks[road.PlannedMarks.Count - 1]);
                    PlayerRoadSavedRoutes.Found(road, freeBuild);
                }
                // The player has a road to where they aim: no more are looked for.
                if (near.Found.Count >= NearbySpots.Most || s_state == ClientPlanState.Ready) near.Stop.Cancel();
                else if (near.Found.Count == 0 && near.Came.IsEmpty && near.Ring + 1 < NearbySpots.Away.Length && !near.Stop.IsCancellationRequested && near.Work.All(t => t.IsCompleted))
                {
                    near.Ring++;
                    LookAround(near);
                }
            }
        }
        if (IsLocked || s_state != ClientPlanState.Refused || s_shown.Refusal is not { } refusal || !NearbySpots.MayHelp(refusal.Code) || !s_shown.HasLiveTail || s_shown.PlannedMarks.Count == 0
            || s_wanted.LiveTarget is not Vector2 aim || !HoeRoadSurveyor.IsSurveyModeActive || Time.unscaledTime - s_wanted.RestSince < NearbySpots.AfterSeconds) return;
        Vector2 spot = s_shown.PlannedMarks[s_shown.PlannedMarks.Count - 1];
        if (Vector2.Distance(aim, spot) >= LiveReplanMoveThreshold) return;
        // Looked at already, or there are some to go to from here.
        if (s_nearby is { } known && (Vector2.Distance(known.Spot, spot) < LiveReplanMoveThreshold || known.Found.Exists(at => Vector2.Distance(at, spot) <= NearbySpots.Away[NearbySpots.Away.Length - 1]))) return;
        DropNearby();
        LookAround(s_nearby = new NearbySearch { Spot = spot, Stakes = s_wanted.Marks.Count, Version = RoadSpatialGrid.RoadNetworkVersion, FreeBuild = freeBuild });
    }

    private static void LookAround(NearbySearch near)
    {
        WorldGenerator? world = WorldGenerator.instance;
        if (world == null || Player.m_localPlayer is not { } player || s_snapshot is not { } snapshot || !snapshot.Holds(near.Version)) return;
        RoadRules rules = RoadRules.OfNetwork, walks = rules.OfAManualRoad();
        Vector3 stands = player.transform.position;
        var places = new ConcurrentQueue<Vector2>(NearbySpots.Around(near.Spot, NearbySpots.Away[near.Ring], new Vector2(stands.x, stands.z)).Where(at =>
            RoadConstants.InWorld(at) && !TooCloseToLastStake(at) && snapshot.Covers(at, 32f) && !snapshot.BlocksPoint(at, out _, out _) && RoadWater.Walked(world, at, walks)
            && !(s_wanted.Marks.Count == 0 && PlayerRoadPolicy.IsOnRoad(at))));
        List<Vector2> stakes = new(s_wanted.Marks);
        PlayerRoadMode mode = stakes.Count == 0 ? PlayerRoadMode.AutoConnectToRoad : s_wanted.Mode;
        PlayerRoadRoute? saved = PlayerRoadSavedRoutes.Through(stakes.Count);
        Island? island = PlayerRoadPolicy.FindIslandNear(rules, stakes.Count > 0 ? stakes[0] : near.Spot);
        string playerId = PlayerRoadSync.LocalPlayerId();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        CancellationToken stop = near.Stop.Token;
        near.Work = Enumerable.Range(0, Math.Min(NearbyThreads, places.Count)).Select(_ => (Task)RoadParallel.BehindTheGame(() =>
        {
            while (!stop.IsCancellationRequested && places.TryDequeue(out Vector2 at))
            {
                ClientPlanOutcome road = RunClientPlan(world, rules, snapshot, island, new List<Vector2>(stakes) { at }, mode, near.Version, playerId, now, stop, stakes.Count, near.FreeBuild, saved,
                    learnsAlone: true);
                if (road.Success) near.Came.Enqueue(road);
                else road.Unfinished?.Stop();
            }
            return true;
        }, stop)).ToArray();
        foreach (Task work in near.Work)
            work.ContinueWith(t => ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadClientPlanner] The look for a road near a refused spot failed: {t.Exception?.GetBaseException()}"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }
}
