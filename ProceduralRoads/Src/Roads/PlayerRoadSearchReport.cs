using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>What a way of a player's search is doing: nothing now (its turn over, or not come yet), looking for a way, working out a
/// crossing on it, laying a staircase, or checking the road found.</summary>
internal enum PlayerRoadStep { None, Path, Crossing, Staircase, Check }

/// <summary>
/// What a player's road search does and did: the one count of its work, said in one line as it ends (<see cref="Said"/>) and read by
/// the scouting panel while it runs (<see cref="Now"/>). Its ways may run at once, each on one thread at a time, which alone writes its
/// counts; a reader on another thread may see one a moment old.
/// </summary>
internal sealed class PlayerRoadSearchReport
{
    /// <summary>One way's work: its searches (path found or not) and the checks of the paths they found.</summary>
    internal sealed class Way
    {
        internal readonly PlayerRoadClientPlanner.SearchLine Line;
        /// <summary>Whether it searches on the finer grid (PlayerRoadClientPlanner.CloserCell).</summary>
        internal readonly bool Closer;
        internal readonly Stopwatch Search = new(), Check = new();
        internal int Tries;
        internal bool RanOut;
        private volatile PlayerRoadStep m_step;
        private long m_steps, m_stepsBefore;
        private volatile RoadPathfinder? m_finder;
        [ThreadStatic] private static Way? t_mine;

        internal Way(PlayerRoadClientPlanner.SearchLine line, bool closer = false) => (Line, Closer) = (line, closer);

        internal PlayerRoadStep Step => m_step;
        /// <summary>The steps its searches took, the one running now among them.</summary>
        internal long Steps => m_steps + (m_finder is { } now ? now.StepsTaken - m_stepsBefore : 0);

        /// <summary>This thread works for this way until disposed.</summary>
        internal Doing Turn()
        {
            Way? before = t_mine;
            t_mine = this;
            m_step = PlayerRoadStep.Path;
            return new Doing(this, PlayerRoadStep.None, before, true);
        }

        /// <summary>The way this thread works for, if any, is at <paramref name="step"/> until disposed.</summary>
        internal static Doing At(PlayerRoadStep step)
        {
            if (t_mine is not { } way) return default;
            var doing = new Doing(way, way.m_step, null, false);
            way.m_step = step;
            return doing;
        }

        internal readonly struct Doing : IDisposable
        {
            private readonly Way? m_way, m_mineBefore;
            private readonly PlayerRoadStep m_before;
            private readonly bool m_turn;
            internal Doing(Way way, PlayerRoadStep before, Way? mineBefore, bool turn) => (m_way, m_before, m_mineBefore, m_turn) = (way, before, mineBefore, turn);
            public void Dispose()
            {
                if (m_way == null) return;
                m_way.m_step = m_before;
                if (m_turn) t_mine = m_mineBefore;
            }
        }

        /// <summary>A search of <paramref name="finder"/>'s, timed and its steps counted, stopped or not.</summary>
        internal T Searching<T>(RoadPathfinder finder, Func<T> search)
        {
            m_stepsBefore = finder.StepsTaken;
            m_finder = finder;
            Search.Start();
            try { return search(); }
            finally
            {
                Search.Stop();
                long taken = finder.StepsTaken - m_stepsBefore;
                m_finder = null;
                m_steps += taken;
                RanOut |= finder.LastSearchRanOut;
            }
        }

        /// <summary>The check of a road found, timed.</summary>
        internal T Checking<T>(Func<T> check)
        {
            using Doing doing = At(PlayerRoadStep.Check);
            Check.Start();
            try { return check(); }
            finally { Check.Stop(); }
        }
    }

    private static readonly List<PlayerRoadSearchReport> s_running = new();
    private static PlayerRoadSearches.Ended? s_last;

    private readonly PlayerRoadTry m_try;
    private readonly Vector2 m_aim;
    private readonly Vector2? m_from;
    private readonly Stopwatch m_clock = Stopwatch.StartNew();
    private readonly List<Way> m_ways = new();

    private readonly bool m_trackGlobal;

    /// <summary>A search starts. <paramref name="from"/>: the end of the road found before that it goes on from; null for none.</summary>
    internal PlayerRoadSearchReport(PlayerRoadTry search, Vector2 aim, Vector2? from, bool trackGlobal = true)
    {
        (m_try, m_aim, m_from, m_trackGlobal) = (search, aim, from, trackGlobal);
        if (m_trackGlobal) lock (s_running) s_running.Add(this);
    }

    internal Way On(PlayerRoadClientPlanner.SearchLine line, bool closer = false)
    {
        lock (m_ways)
        {
            Way? way = m_ways.Find(w => w.Line == line && w.Closer == closer);
            if (way == null) m_ways.Add(way = new Way(line, closer));
            return way;
        }
    }

    /// <summary>A way another search began goes on in this one (PlayerRoadClientPlanner.UnfinishedWay).</summary>
    internal void Adopt(Way way) { lock (m_ways) m_ways.Add(way); }

    /// <summary>The search has ended, and its ways, but one that goes on in the next; <paramref name="offered"/> null where it was stopped.</summary>
    internal void End(PlayerRoadClientPlanner.ClientPlanOutcome? offered)
    {
        m_clock.Stop();
        if (m_trackGlobal)
        {
            lock (s_running)
            {
                s_running.Remove(this);
                // No road better than the one shown: how that one was found stays told.
                if (offered != null && (offered.Success || m_try != PlayerRoadTry.Better))
                    s_last = new PlayerRoadSearches.Ended(offered.Line, offered.Success, offered.LengthMeters, offered.Refusal?.Message, m_clock.Elapsed.TotalSeconds, offered.Closer);
            }
        }
    }

    /// <summary>The survey is over: how its last search ended is told no more.</summary>
    internal static void ForgetLast() { lock (s_running) s_last = null; }

    /// <summary>The searches running now, and how the last that was not stopped ended.</summary>
    internal static PlayerRoadSearches Now()
    {
        var ways = new List<PlayerRoadSearches.Working>();
        lock (s_running)
        {
            for (int i = 0; i < s_running.Count; i++)
                lock (s_running[i].m_ways)
                    foreach (Way way in s_running[i].m_ways)
                        if (way.Step is var step and not PlayerRoadStep.None)
                            ways.Add(new PlayerRoadSearches.Working(way.Line, step, way.Steps, (way.Search.Elapsed + way.Check.Elapsed).TotalSeconds,
                                Left: i < s_running.Count - 1, way.Closer));
            return new PlayerRoadSearches(ways, s_last);
        }
    }

    internal string Said(PlayerRoadClientPlanner.ClientPlanOutcome? offered)
    {
        string ended = offered == null ? "stopped"
            : offered.Success ? $"road of {offered.LengthMeters.ToString("F0", CultureInfo.InvariantCulture)} m by {offered.Line}{(offered.Closer ? " (closer)" : "")}"
            : $"none, {offered.Refusal?.Code}";
        var line = new StringBuilder("[SURVEY] ").Append(m_try).Append(" search to ").Append(At(m_aim));
        if (m_from is Vector2 from) line.Append(" on from ").Append(At(from));
        line.Append(": ").Append(ended).Append(" in ").Append(m_clock.ElapsedMilliseconds).Append(" ms");
        foreach (Way way in m_ways)
            line.Append("; ").Append(way.Line).Append(way.Closer ? " (closer) " : " ").Append(way.Tries).Append(way.Tries == 1 ? " try, " : " tries, ")
                .Append(way.Steps).Append(way.RanOut ? " steps (ran out), search " : " steps, search ")
                .Append(way.Search.ElapsedMilliseconds).Append(" ms, check ").Append(way.Check.ElapsedMilliseconds).Append(way.Step == PlayerRoadStep.None ? " ms" : " ms, goes on");
        return line.ToString();
    }

    private static string At(Vector2 at) => string.Format(CultureInfo.InvariantCulture, "({0:F1}, {1:F1})", at.x, at.y);
}

/// <summary>The player's searches at one moment (<see cref="PlayerRoadSearchReport.Now"/>).</summary>
internal sealed class PlayerRoadSearches
{
    /// <summary>A way at work. <paramref name="Left"/>: for where the player aimed before, left to end by itself. <paramref name="Closer"/>: on the finer grid.</summary>
    internal readonly record struct Working(PlayerRoadClientPlanner.SearchLine Line, PlayerRoadStep Step, long Steps, double Seconds, bool Left, bool Closer = false);
    /// <summary>How a search ended: the way whose road was offered and its length, or whose refusal <paramref name="Why"/> is.</summary>
    internal readonly record struct Ended(PlayerRoadClientPlanner.SearchLine Line, bool Road, float Metres, string? Why, double Seconds, bool Closer = false);

    internal readonly IReadOnlyList<Working> Ways;
    internal readonly Ended? Last;
    internal PlayerRoadSearches(IReadOnlyList<Working> ways, Ended? last) => (Ways, Last) = (ways, last);
    /// <summary>Whether the way to where the player aims now is searched on the finer grid.</summary>
    internal bool LooksCloser => Ways.Any(way => way is { Closer: true, Left: false });
}
