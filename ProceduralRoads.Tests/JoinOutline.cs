using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads.Tests;

/// <summary>The outline round a join of walking pieces, read against the railing laid there (the stretches it leaves open).</summary>
internal static class JoinOutline
{
    private static bool Covers(StairSupport.Walk w, Vector2 p, float margin)
    {
        Vector2 d = p - w.Back;
        float along = Vector2.Dot(d, w.Dir), across = Vector2.Dot(d, w.Right);
        return along >= -margin && along <= w.Depth + margin && Mathf.Abs(across) <= w.Across / 2f + margin;
    }

    private static float HalfLength(string prefab) => prefab switch
    {
        StairRailing.ShortRailPrefab => 0.5f,
        _ => 1f,
    };

    private static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>The points round the join's outline (the walking pieces' edges with nothing walked past them) with no rail
    /// or post along them: the stretches the railing leaves open, as (where, how long).</summary>
    internal static List<(Vector2 at, float length)> OpenOutline(List<StairSupport.Walk> walks, IEnumerable<StructurePiece> railing,
        Vector2 join, float reach = 2.5f)
    {
        var rails = new List<(Vector2 a, Vector2 b)>();
        var posts = new List<Vector2>();
        foreach (StructurePiece r in railing)
        {
            var at = new Vector2(r.Position.x, r.Position.z);
            if (r.Kind == StructurePieceKind.Post) { posts.Add(at); continue; }
            if (r.Kind != StructurePieceKind.Beam) continue;
            Vector2 axis = StairLayout.Forward(r.YawDegrees + 90f) * HalfLength(r.Prefab);
            rails.Add((at - axis, at + axis));
        }
        var open = new List<(Vector2, float)>();
        foreach (StairSupport.Walk w in walks)
        for (int e = 0; e < 4; e++)
        {
            // Right, front, left, back: its two ends and the way out.
            Vector2 a, b, outward;
            float h = w.Across / 2f;
            switch (e)
            {
                case 0: a = w.At(0f, h); b = w.At(w.Depth, h); outward = w.Right; break;
                case 1: a = w.At(w.Depth, h); b = w.At(w.Depth, -h); outward = w.Dir; break;
                case 2: a = w.At(w.Depth, -h); b = w.At(0f, -h); outward = -w.Right; break;
                default: a = w.At(0f, -h); b = w.At(0f, h); outward = -w.Dir; break;
            }
            float len = Vector2.Distance(a, b);
            Vector2? start = null;
            Vector2 last = a;
            int n = Mathf.CeilToInt(len / 0.05f);
            for (int s = 1; s < n; s++)
            {
                Vector2 p = Vector2.Lerp(a, b, s / (float)n);
                bool outline = Vector2.Distance(p, join) <= reach && !walks.Any(o => Covers(o, p + outward * 0.15f, 0f))
                    && !walks.Any(o => !o.Equals(w) && Covers(o, p, -0.03f));
                bool held = rails.Any(r => ToSegment(p, r.a, r.b) < 0.12f) || posts.Any(q => Vector2.Distance(q, p) < 0.2f);
                if (outline && !held) { start ??= p; last = p; }
                else if (start is Vector2 s0) { open.Add((s0, Vector2.Distance(s0, last) + 0.05f)); start = null; }
            }
            if (start is Vector2 s1) open.Add((s1, Vector2.Distance(s1, last) + 0.05f));
        }
        return open;
    }
}
