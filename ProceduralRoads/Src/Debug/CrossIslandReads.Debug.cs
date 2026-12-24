using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace ProceduralRoads;

internal static partial class CrossIslandReads
{
    internal static string Describe()
    {
        var parts = new System.Collections.Generic.List<string>();
        for (int i = 0; i < s_counts.Length; i++) parts.Add($"{Names[i]} {Interlocked.Read(ref s_counts[i])}");
        string text = $"{Total} read(s) passed over another island's work (" + string.Join(", ", parts) + ")";
        if (HiddenSkips != 0) text += $"; {HiddenSkips} read(s) off a worker passed over an island still hidden";
        return s_samples.IsEmpty ? text : text + "; first: " + string.Join("; ", s_samples);
    }

    /// <summary>Reads off a worker that passed over a hidden island: meant, so not in <see cref="Total"/>.</summary>
    internal static long HiddenSkips => Interlocked.Read(ref s_hiddenSkips);

    internal static long Total { get { long t = 0; for (int i = 0; i < s_counts.Length; i++) t += Interlocked.Read(ref s_counts[i]); return t; } }
}
