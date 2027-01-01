using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A surveyed road's dots as its Construction Yard keeps them, for the rope along it: written by the server from the road it verified
/// (<see cref="PlayerRoadVerificationResult.Dots"/>), only ever read to show them. Pure.</summary>
internal static class RouteDots
{
    /// <summary>More dots than any player's road has.</summary>
    internal const int Most = 4096;
    /// <summary>A dot this far from the one before it, metres, is no part of the same rope, and none is this high or low.</summary>
    internal const float Farthest = 20f, Highest = 5000f;
    private const int Bytes = 3 * sizeof(float) + 1;

    internal static byte[] Write(IReadOnlyList<PreviewDot> dots)
    {
        using var ms = new MemoryStream(dots.Count * Bytes);
        using var w = new BinaryWriter(ms);
        foreach (PreviewDot dot in dots)
        {
            w.Write(dot.Position.x);
            w.Write(dot.Position.y);
            w.Write(dot.Position.z);
            w.Write((byte)((int)dot.Kind | (int)dot.Stand << 3 | (dot.Apart ? 1 << 5 : 0)));
        }
        return ms.ToArray();
    }

    /// <summary>The dots in <paramref name="data"/>, which any client can write: none where it is no road's.</summary>
    internal static List<PreviewDot> Read(byte[]? data)
    {
        var none = new List<PreviewDot>();
        if (data == null || data.Length % Bytes != 0 || data.Length / Bytes is < 2 or > Most) return none;
        var dots = new List<PreviewDot>(data.Length / Bytes);
        using var r = new BinaryReader(new MemoryStream(data));
        while (dots.Count < dots.Capacity)
        {
            var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int what = r.ReadByte();
            var kind = (PreviewDotKind)(what & 7);
            if (!RoadConstants.InWorld(new Vector2(at.x, at.z)) || !(Mathf.Abs(at.y) < Highest) || kind >= PreviewDotKind.Refused || what >= 1 << 6) return none;
            dots.Add(new PreviewDot(at, kind, Stand: (PreviewDotStand)(what >> 3 & 3),
                Apart: what >> 5 != 0 || dots.Count > 0 && Vector3.Distance(dots[dots.Count - 1].Position, at) > Farthest));
        }
        return dots;
    }

    /// <summary>The nearest of <paramref name="dots"/> to <paramref name="from"/>, over the ground; null where there are none.</summary>
    internal static Vector3? Nearest(IReadOnlyList<PreviewDot> dots, Vector3 from)
    {
        Vector3? nearest = null;
        float least = float.PositiveInfinity;
        for (int i = 0; i < dots.Count; i++)
        {
            float dx = dots[i].Position.x - from.x, dz = dots[i].Position.z - from.z, away = dx * dx + dz * dz;
            if (away < least) (nearest, least) = (dots[i].Position, away);
        }
        return nearest;
    }

    /// <summary>How far <paramref name="from"/> is, over the ground, from the nearest of <paramref name="dots"/>; infinite where there are none.</summary>
    internal static float MetersTo(IReadOnlyList<PreviewDot> dots, Vector3 from) =>
        Nearest(dots, from) is Vector3 at ? Vector2.Distance(new Vector2(at.x, at.z), new Vector2(from.x, from.z)) : float.PositiveInfinity;
}
