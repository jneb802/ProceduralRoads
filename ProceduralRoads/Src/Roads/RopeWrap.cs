using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The knot of a rope at an upright post: a coil about it, close to the wood, its ends tucked into the post. The rope that comes runs
/// into a turn below its middle, the one that goes on leaves from the turn above. Pure.</summary>
internal static class RopeWrap
{
    /// <summary>The coil's turns about a post of the rope's own, and about a survey stake. Even: the middle is between two turns (<see cref="HeightAt"/>).</summary>
    internal const int OnPost = 2, OnStake = 4;
    /// <summary>How far out from its middle a post's flat sides are, of its corners.</summary>
    private const float Flats = 0.93f;
    /// <summary>How near the wood the middle of the rope comes, of its thickness: drawn tight, its round side lies in the wood, and no groove shows between the two from above.</summary>
    private const float Pressed = 0.45f;
    /// <summary>Points to a turn; and of a turn, how much each end takes to tuck in.</summary>
    private const int Steps = 14;
    private const float Tuck = 3f / Steps;

    /// <summary>How much higher each turn is than its last, a little pressed together.</summary>
    private static float Pitch(float rope) => 2f * rope * 0.94f;

    /// <summary>How far the knot of a rope <paramref name="rope"/> thick from its middle reaches over and under its own middle.</summary>
    internal static float Reach(float rope, int turns) => turns * Pitch(rope) / 2f + rope;

    /// <summary>How far the rope's middle goes round from that of a post <paramref name="post"/> thick from its own to its corners.</summary>
    internal static float Round(float post, float rope) => post * Flats + rope * Pressed;

    /// <summary>The middle line of a coil of <paramref name="turns"/> about a post <paramref name="post"/> thick from its own middle, the knot's middle at the origin.</summary>
    internal static List<Vector3> Line(float post, float rope, int turns)
    {
        var line = new List<Vector3>();
        int steps = Mathf.RoundToInt((turns + 2f * Tuck) * Steps);
        for (int s = 0; s <= steps; s++)
        {
            float t = s / (float)Steps - Tuck, angle = t * (Mathf.PI * 2f);
            float outside = Mathf.Clamp01(Mathf.Min((t + Tuck) / Tuck, (turns + Tuck - t) / Tuck));
            float radius = Mathf.Lerp(post * 0.15f, Round(post, rope), outside);
            // Level where it goes into the post: it does not climb out of its own turn.
            line.Add(new Vector3(Mathf.Cos(angle) * radius, (Mathf.Clamp(t, 0f, turns) - turns / 2f) * Pitch(rope), Mathf.Sin(angle) * radius));
        }
        return line;
    }

    /// <summary>How high over the knot's middle the coil passes on the post's side towards (<paramref name="x"/>, <paramref name="z"/>), seen from the post turned
    /// <paramref name="yaw"/> degrees about: of its turns there the first under the middle, or where the rope <paramref name="leaves"/>, the first over it.</summary>
    internal static float HeightAt(float x, float z, float yaw, float rope, bool leaves)
    {
        float turned = Mathf.Atan2(z, x) / (Mathf.PI * 2f) + yaw / 360f, share = turned - Mathf.Floor(turned);
        return (leaves ? share : share - 1f) * Pitch(rope);
    }
}
