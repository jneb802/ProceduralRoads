using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Parts of one thing that each stand on the ground at their own place in it, made as if that were level: a Construction Yard's posts and piles, what stands about a
/// survey stake's mast.</summary>
internal sealed class GroundedParts
{
    private readonly List<(Transform shown, Vector2 off, float up)> m_parts = new();

    internal int Count => m_parts.Count;

    /// <summary>Adds <paramref name="shown"/>, which stands <paramref name="off"/> the middle, across and along.</summary>
    internal void Add(Transform shown, Vector2 off) => m_parts.Add((shown, off, 0f));

    internal void Clear() => m_parts.Clear();

    /// <summary>How high part <paramref name="i"/> stands over the level of the thing's middle.</summary>
    internal float Up(int i) => m_parts[i].up;
    internal Transform Shown(int i) => m_parts[i].shown;

    /// <summary>Moves each up or down to the <paramref name="ground"/> at its place in <paramref name="frame"/>, the thing they are of; whether any moved.</summary>
    internal bool Stand(Transform frame, Func<float, float, float> ground)
    {
        bool moved = false;
        for (int i = 0; i < m_parts.Count; i++)
        {
            var (shown, off, was) = m_parts[i];
            Vector3 at = frame.TransformPoint(new Vector3(off.x, 0f, off.y));
            float up = ground(at.x, at.z) - at.y;
            if (up == was || shown == null) continue;
            shown.localPosition += new Vector3(0f, up - was, 0f);
            m_parts[i] = (shown, off, up);
            moved = true;
        }
        return moved;
    }
}
