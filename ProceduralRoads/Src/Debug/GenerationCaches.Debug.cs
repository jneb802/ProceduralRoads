using System;
using System.Collections.Generic;

namespace ProceduralRoads;

internal static partial class GenerationCaches
{
    /// <summary>What the caches let go of since the last report counted, by name (<see cref="Retire"/>).</summary>
    private static readonly Dictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)> s_retired = new(StringComparer.Ordinal);

    static partial void RetireStats(IGenerationCacheStats cache) => Count(s_retired, cache);

    private static void Count(IDictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)> by, IGenerationCacheStats c)
    {
        c.Take(out long hit, out long miss, out long evict, out long clears, out int size, out int peak);
        by.TryGetValue(c.Name, out var t);
        by[c.Name] = (t.hit + hit, t.miss + miss, t.evict + evict, t.clears + clears, t.size + size, Math.Max(t.peak, peak), t.n + 1, c.Policy, c.BytesPerEntry);
    }

    /// <summary>One "[cache] name hit= miss= evict= size= peak=" line per cache name since the last report (every thread's cache of that
    /// name together: size is their sum, peak the largest one), counters then reset; the estimated total held and its peak; and the
    /// process's peak memory.</summary>
    internal static List<string> Report()
    {
        var by = new SortedDictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)>(StringComparer.Ordinal);
        lock (s_lock)
        {
            foreach (var kv in s_retired) by[kv.Key] = kv.Value;
            s_retired.Clear();
            for (int i = s_all.Count - 1; i >= 0; i--)
            {
                if (!s_all[i].TryGetTarget(out IGenerationCacheStats? c)) { s_all.RemoveAt(i); continue; }
                Count(by, c);
            }
        }
        var lines = new List<string>();
        foreach (var kv in by)
        {
            var t = kv.Value;
            lines.Add($"[cache] {kv.Key} hit={t.hit} miss={t.miss} evict={t.evict} size={t.size} peak={t.peak} clears={t.clears} instances={t.n} policy={t.policy} estBytesPerEntry={t.bytes}");
        }
        lines.Add($"[cache] total estHeldMB={System.Threading.Interlocked.Read(ref s_totalBytes) >> 20} estPeakMB={System.Threading.Interlocked.Read(ref s_peakBytes) >> 20} estPeakKB={System.Threading.Interlocked.Read(ref s_peakBytes) >> 10}");
        using (var p = System.Diagnostics.Process.GetCurrentProcess())
            lines.Add($"[cache] process peakWorkingSetMB={p.PeakWorkingSet64 >> 20} peakPagedMB={p.PeakPagedMemorySize64 >> 20} workingSetMB={p.WorkingSet64 >> 20} gcHeapMB={GC.GetTotalMemory(false) >> 20}");
        return lines;
    }
}
