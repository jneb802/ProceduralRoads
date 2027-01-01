using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>What of a surveyed route its markers stand on: up to where it is refused, for what is red cannot be built. While the player aims, a route may be
/// refused for a moment only: the markers of the last good one stay that long, and those of a good one are laid at once. Pure.</summary>
internal sealed class RouteMarksRed
{
    /// <summary>How long the last good route's markers stay when a route is refused, seconds.</summary>
    internal const float Stays = 0.6f;

    private bool m_good;
    private float m_red = float.NegativeInfinity;

    /// <summary>How many dots of the route, from its start, are not refused; none where that is no route.</summary>
    internal static int Good(IReadOnlyList<PreviewDot> dots)
    {
        int good = 0;
        while (good < dots.Count && dots[good].Kind != PreviewDotKind.Refused) good++;
        return good < 2 ? 0 : good;
    }

    /// <summary>The stakes of a route whose end is refused: the one there is none of its markers' any more, and the others' numbers go on without it.</summary>
    internal static (List<T> stakes, int start, int end) WithoutEnd<T>(IReadOnlyList<T> stakes, int start, int end)
    {
        var left = new List<T>(stakes);
        if (end >= 0) left.RemoveAt(end);
        return (left, start == end ? -1 : end >= 0 && start > end ? start - 1 : start, -1);
    }

    /// <summary>Asked each frame with the route shown: whether the markers now standing stay as they are, whatever it is.</summary>
    internal bool Keeps(bool refused, float now)
    {
        if (!refused) { m_good = true; return false; }
        if (m_good) (m_good, m_red) = (false, now);
        return now - m_red < Stays;
    }

    /// <summary>No route is shown: the next has none before it.</summary>
    internal void Forget() => (m_good, m_red) = (false, float.NegativeInfinity);
}
