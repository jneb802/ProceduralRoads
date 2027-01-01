using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// How the survey's own lines lie in the game's box for the piece in hand (Hud.m_buildHud's SelectedInfo): over its foot, or over what the piece
/// costs where the game shows that there, under the game's
/// title and description, which hang from its top. The box is made as high as both need, and no lower than the game's. Canvas units, so the
/// same at any size of screen and any UI scale. Pure.
/// </summary>
internal static class SurveyPanel
{
    /// <summary>The lines' distance from the box's foot, from both its sides together, and from the game's own lines at least.</summary>
    internal const float Foot = 8f, Sides = 16f, Gap = 4f;
    /// <summary>Within: what is left free aside and over and under, what is between two parts, and the line that divides them from the game's.</summary>
    internal const int PadAside = 10, PadOver = 4;
    internal const float Spacing = 4f, Divider = 1f;
    internal const float BodySize = 13.5f, ControlsSize = 12.5f, BodyLineSpacing = 3f, ControlsLineSpacing = 2f;

    /// <summary>The box's height: <paramref name="own"/> the game's, <paramref name="over"/> how far its own lines reach down from its top,
    /// <paramref name="lines"/> the height of the survey's, <paramref name="costs"/> how far what the piece costs reaches up from its foot.</summary>
    internal static float Height(float own, float over, float lines, float costs = 0f) => Mathf.Max(own, over + Gap + lines + LinesFrom(costs));

    /// <summary>How far over the box's foot the survey's lines begin.</summary>
    internal static float LinesFrom(float costs) => costs > 0f ? costs + Gap : Foot;

    /// <summary>What the box was last made to fit. It is fitted again as a text or the box itself is another, and once more the frame after:
    /// the game lays out its own lines later in a frame than the survey's are written.</summary>
    internal sealed class Fitted
    {
        private const int Frames = 2;
        private object? m_lines;
        private Vector2 m_size;
        private string? m_title, m_description, m_heading, m_body, m_controls;
        private int m_left, m_costs;

        /// <summary>Whether the box, <paramref name="size"/> now, is to be fitted this frame to the game's title and description and the
        /// survey's <paramref name="lines"/>, which say <paramref name="heading"/>, <paramref name="body"/> and <paramref name="controls"/>,
        /// over <paramref name="costs"/> things the piece costs.</summary>
        internal bool Due(object lines, Vector2 size, string? title, string? description, string? heading, string? body, string? controls, int costs = 0)
        {
            if (!ReferenceEquals(lines, m_lines) || size != m_size || title != m_title || description != m_description
                || heading != m_heading || body != m_body || controls != m_controls || costs != m_costs)
            {
                (m_lines, m_size, m_title, m_description) = (lines, size, title, description);
                (m_heading, m_body, m_controls, m_costs) = (heading, body, controls, costs);
                m_left = Frames;
            }
            if (m_left == 0) return false;
            m_left--;
            return true;
        }

        internal void Forget() => m_lines = null;
    }
}
