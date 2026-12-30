using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// What a road planned outside generation goes round on this thread, as one thing: the zones it avoids (NetworkCutoff.AvoidWhilePlanning) and what a
/// client's snapshot, or an attempt before it, has it keep out of (RoadLocationProtection.UseKeepOutOverlay, RoadNetworkGenerator.UseCrossingOverlay,
/// StairStructures.UsePlanningOverlay, WalkOn.UsePlanningOverlay). The same content is the same object, for as long as anybody holds it, so what is remembered of a search is
/// told apart by it with one comparison (NetworkCutoff.PlanningStamp) and is found again by every search that goes round the same. What stands there of it
/// (<see cref="Standing"/>) is all the terrain's answers read, so they outlast an attempt that learns where not to lead its line.
/// The one owner of it (docs/OWNERS.md).
/// </summary>
internal sealed class GoesRound
{
    /// <summary>KeepOuts: what the road's line goes round. Places: those of them that stand there (RoadLocationProtection.UseKeepOutOverlay).</summary>
    internal enum Part { Zones, KeepOuts, Places, Crossings, Staircases, WalkOns }
    private const int Parts = 6;

    [ThreadStatic] private static GoesRound? t_now;
    /// <summary>How many threads' parts are in force: 0 while only a network is planned.</summary>
    private static volatile int s_active;
    private static readonly List<WeakReference<GoesRound>> s_known = new();

    /// <summary>What the network's own planning goes round, where this thread's road avoids no zones of its own; else null.</summary>
    private readonly object? m_network;
    private readonly object?[] m_parts;
    private readonly int m_hash;
    private static int s_made;
    private readonly int m_number = System.Threading.Interlocked.Increment(ref s_made);
    private GoesRound? m_standing, m_butKeepOuts;

    private GoesRound(object? network, object?[] parts)
    {
        (m_network, m_parts) = (network, parts);
        m_hash = network == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(network);
        foreach (object? part in parts) m_hash = unchecked(m_hash * 397 ^ (part?.GetHashCode() ?? 0));
    }

    /// <summary>This thread's, where it has any; else <paramref name="network"/>, what the network's own planning goes round.</summary>
    internal static object Now(object network)
    {
        if (s_active == 0 || t_now is not { } now) return network;
        // The network's own were replaced meanwhile.
        if (now.m_network != null && !ReferenceEquals(now.m_network, network)) t_now = now = Known(network, now.m_parts);
        return now;
    }

    /// <summary><see cref="Now"/> but for the keep-outs its line is led round, of which an answer holds for itself what it read (RoadLocationProtection.LineRead).</summary>
    internal static object NowButKeepOuts(object network) => ReferenceEquals(Now(network), network) ? network : t_now!.m_butKeepOuts ?? network;

    /// <summary>What of this thread's stands there: all but the zones and what only the road's line is led round. Null: nothing.</summary>
    internal static object? Standing => s_active == 0 ? null : t_now?.m_standing;

    /// <summary>The number of this thread's, or of what of it stands there (<paramref name="standing"/>, <see cref="Standing"/>); 0 for none. The same number,
    /// the same content: what was read under it is known by that and does not hold it.</summary>
    internal static int NumberNow(bool standing) => s_active == 0 ? 0 : (standing ? t_now?.m_standing : t_now)?.m_number ?? 0;

    /// <summary>On this thread, until disposed: <paramref name="part"/> is <paramref name="content"/> (none: as without it).</summary>
    internal static IDisposable Using<T>(Part part, IEnumerable<T> content) where T : struct, IEquatable<T>
    {
        GoesRound? before = t_now;
        object?[] parts = before == null ? new object?[Parts] : (object?[])before.m_parts.Clone();
        var its = new Content<T>(content);
        parts[(int)part] = its.Items.Length > 0 || part == Part.Zones ? its : null;
        t_now = Array.TrueForAll(parts, p => p == null) ? null : Known(NetworkCutoff.NetworkPlanning, parts);
        System.Threading.Interlocked.Increment(ref s_active);
        return new Undoing(() =>
        {
            t_now = before;
            System.Threading.Interlocked.Decrement(ref s_active);
        });
    }

    private static GoesRound Known(object? network, object?[] parts)
    {
        var made = new GoesRound(parts[(int)Part.Zones] != null ? null : network, parts);
        var less = (object?[])parts.Clone();
        less[(int)Part.KeepOuts] = null;
        made.m_butKeepOuts = Array.TrueForAll(less, p => p == null) ? null : parts[(int)Part.KeepOuts] == null ? made : Known(network, less);
        less = (object?[])less.Clone();
        less[(int)Part.Zones] = null;
        made.m_standing = Array.TrueForAll(less, p => p == null) ? null
            : network == null && parts[(int)Part.Zones] == null && parts[(int)Part.KeepOuts] == null ? made : Known(null, less);
        lock (s_known)
        {
            for (int i = s_known.Count - 1; i >= 0; i--)
                if (!s_known[i].TryGetTarget(out GoesRound? known)) s_known.RemoveAt(i);
                else if (made.IsAs(known)) return known;
            s_known.Add(new WeakReference<GoesRound>(made));
        }
        return made;
    }

    private bool IsAs(GoesRound other)
    {
        if (m_hash != other.m_hash || !ReferenceEquals(m_network, other.m_network)) return false;
        for (int i = 0; i < Parts; i++) if (!Equals(m_parts[i], other.m_parts[i])) return false;
        return true;
    }

    private sealed class Content<T> where T : struct, IEquatable<T>
    {
        internal readonly T[] Items;
        private readonly int m_hash;

        internal Content(IEnumerable<T> items)
        {
            Items = new List<T>(items).ToArray();
            foreach (T item in Items) m_hash = unchecked(m_hash * 397 ^ item.GetHashCode());
        }

        public override int GetHashCode() => m_hash;
        public override bool Equals(object? obj)
        {
            if (obj is not Content<T> other || m_hash != other.m_hash || Items.Length != other.Items.Length) return false;
            for (int i = 0; i < Items.Length; i++) if (!Items[i].Equals(other.Items[i])) return false;
            return true;
        }
    }
}
