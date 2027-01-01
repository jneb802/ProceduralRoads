using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Where the stake at an end of a surveyed road stands: on open ground beside the road, never on paving.</summary>
internal static class SurveyStakePlace
{
    private const float HalfRoad = RoadConstants.RoadWidth * 0.5f;
    /// <summary>A stake is clear of a road laid before this far from its line, metres.</summary>
    internal const float Clear = HalfRoad + 0.90f;
    /// <summary>And of the surveyed road's own line.</summary>
    internal const float ClearOfItsOwn = HalfRoad + 0.60f;

    /// <summary>How far along the road from its end a stake may stand, and beside its line: the nearest first, then on past the end the other way.</summary>
    private static readonly (float on, float beside)[] s_places = Places();

    private static (float, float)[] Places()
    {
        var places = new List<(float, float)> { (HalfRoad + 1.8f, HalfRoad + 1.35f), (HalfRoad + 3.8f, HalfRoad + 1.55f), (HalfRoad + 6f, HalfRoad + 1.55f) };
        foreach (float beside in new[] { HalfRoad + 1.55f, HalfRoad + 3f, HalfRoad + 5f, HalfRoad + 8f })
            foreach (float on in new[] { HalfRoad + 1.8f, HalfRoad + 6f, HalfRoad + 9f, HalfRoad + 13f, 0f, -HalfRoad - 2f, -HalfRoad - 6f })
                places.Add((on, beside));
        return places.ToArray();
    }

    /// <summary>The place for the stake at the end of a road that is <paramref name="road"/> from that end on: the first beside it, on either side,
    /// that is <paramref name="walked"/>, off its own line and not <paramref name="paved"/> (a road laid before within <see cref="Clear"/>). None: no stake.</summary>
    internal static Vector2? Beside(IReadOnlyList<Vector2> road, Func<Vector2, bool> walked, Func<Vector2, bool> paved)
    {
        Vector2 on = road.Count > 1 && (road[1] - road[0]).sqrMagnitude > 0.001f ? (road[1] - road[0]).normalized : new Vector2(0f, 1f);
        Vector2 right = new(on.y, -on.x);
        foreach (var (forward, beside) in s_places)
            foreach (float side in new[] { beside, -beside })
            {
                Vector2 at = road[0] + on * forward + right * side;
                if (!OnItsOwn(road, at) && walked(at) && !paved(at)) return at;
            }
        return null;
    }

    /// <summary>The place of one end's stake, looked for again only as the part of the route it was chosen by, or the network, is another.</summary>
    internal sealed class Kept
    {
        /// <summary>So many of the route's dots from its end on are looked at.</summary>
        private const int Looked = 12;
        private readonly List<Vector2> m_road = new();
        private int m_network;
        private Vector2? m_at;

        internal Vector2? Beside(IReadOnlyList<PreviewDot> route, bool fromEnd, int network, Func<Vector2, bool> walked, Func<Vector2, bool> paved)
        {
            if (route.Count < 2) return null;
            int count = Math.Min(route.Count, Looked);
            bool same = m_road.Count == count && m_network == network;
            for (int i = 0; same && i < count; i++) same = m_road[i] == At(i);
            if (same) return m_at;
            m_road.Clear();
            for (int i = 0; i < count; i++) m_road.Add(At(i));
            m_network = network;
            return m_at = SurveyStakePlace.Beside(m_road, walked, paved);

            Vector2 At(int i)
            {
                Vector3 p = route[fromEnd ? route.Count - 1 - i : i].Position;
                return new Vector2(p.x, p.z);
            }
        }

        internal void Forget() => m_road.Clear();
    }

    private static bool OnItsOwn(IReadOnlyList<Vector2> road, Vector2 at)
    {
        for (int i = 1; i < road.Count; i++) if (Geometry2D.DistanceToSegment(at, road[i - 1], road[i]) < ClearOfItsOwn) return true;
        return false;
    }
}
