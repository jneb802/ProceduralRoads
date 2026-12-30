using UnityEngine;

namespace ProceduralRoads;

/// <summary>Whether the red light stands at the spot a surveyed road is refused at: once the spot has held for a moment, so one passed
/// while walking does not flash, and only from near enough to go round it, and far enough that it never fills the view of a player
/// standing in it.</summary>
internal sealed class RefusalBeam
{
    /// <summary>Nearer than this no beam stands, and none is spoken of (RoadExtensionMessages).</summary>
    internal const float ShownFrom = 10f;
    /// <summary>Farther than this the player can do nothing about the spot from where they are: no beam, and no distance told.</summary>
    internal const float ShownTo = 60f;
    /// <summary>Whether a spot this far away is marked and spoken of.</summary>
    internal static bool Marks(float distance) => distance >= ShownFrom && distance <= ShownTo;
    /// <summary>Hidden, it stands again only from this much farther, so it does not flicker at the edge.</summary>
    private const float Slack = 2f;
    private const float HoldsFor = 1f;
    /// <summary>A refusal this close to the last is the same spot, looked at again.</summary>
    private const float SameSpot = 8f;

    private Vector2? m_spot;
    private float m_since;
    private bool m_shown;

    /// <summary>Asked each frame: <paramref name="spot"/> the refusal's (null: none), <paramref name="viewer"/> where the player
    /// stands, <paramref name="now"/> in seconds.</summary>
    internal bool Stands(Vector2? spot, Vector2 viewer, float now)
    {
        if (spot is not Vector2 at) { m_spot = null; return m_shown = false; }
        if (m_spot is not Vector2 was || Vector2.Distance(was, at) > SameSpot) { m_since = now; m_shown = false; }
        m_spot = at;
        float slack = m_shown ? 0f : Slack, away = Vector2.Distance(viewer, at);
        return m_shown = now - m_since >= HoldsFor && away >= ShownFrom + slack && away <= ShownTo - slack;
    }
}
