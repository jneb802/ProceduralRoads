using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static ProceduralRoads.CheckpointCodec;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    /// <summary>
    /// Hidden island <paramref name="tag"/>'s own records, for its checkpoint (<see cref="IslandImage"/>): its start points in the
    /// order it recorded them (each with the label it was given: a routed road's is its own, so no run-wide road number is
    /// owed), its arrival identities and stand-offs as written (off level, custom, kept stand-off: each key added, changed or
    /// taken away), its entrance staircase memo and budget as written (the starts onto its landings not laid out again, each
    /// landing's starts spent: <see cref="EntryStairsPerLocation"/>), and its tally (what it counted for the summary, folded in at
    /// its show).
    /// </summary>
    internal static void WriteIslandRecords(BinaryWriter w, int tag)
    {
        List<(Vector2 position, string label)> starts;
        lock (m_recordGate) starts = m_stagedStarts.TryGetValue(tag, out var staged) ? new(staged) : new();
        w.Write(starts.Count);
        foreach (var (position, label) in starts) { WriteVector2(w, position); w.Write(label); }
        m_offLevel.WriteStaged(tag, w, CompareKey, WriteKey, (bw, v) => bw.Write(v));
        m_customLocations.WriteStaged(tag, w, CompareKey, WriteKey, (bw, v) => bw.Write(v));
        m_standOffRadius.WriteStaged(tag, w, CompareKey, WriteKey, (bw, v) => bw.Write(v));
        WriteEntryStairs(w, tag);
        w.Write(s_islandTallies.TryGetValue(tag, out IslandTally? t));
        if (t == null) return;
        foreach (int count in t.Counts) w.Write(count);
        var reasons = t.Reasons.ToList();
        reasons.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        w.Write(reasons.Count);
        foreach (var reason in reasons) { w.Write(reason.Key); w.Write(reason.Value); }
    }

    /// <summary>Hidden island <paramref name="tag"/>'s own records read back (<see cref="WriteIslandRecords"/>) where it has
    /// none: on the island's thread (IslandImage.Restore), before its routing resumes.</summary>
    internal static void ReadIslandRecords(BinaryReader r, int tag)
    {
        int n = Count(r, 9);
        var starts = new List<(Vector2 position, string label)>(n);
        for (int i = 0; i < n; i++) starts.Add((ReadVector2(r), r.ReadString()));
        lock (m_recordGate)
        {
            if (m_stagedStarts.ContainsKey(tag)) throw new InvalidOperationException($"island {tag} already has start points");
            if (starts.Count > 0) m_stagedStarts[tag] = starts;
        }
        m_offLevel.ReadStaged(tag, r, 9, ReadKey, bw => bw.ReadBoolean());
        m_customLocations.ReadStaged(tag, r, 9, ReadKey, bw => bw.ReadBoolean());
        m_standOffRadius.ReadStaged(tag, r, 9, ReadKey, bw => bw.ReadSingle());
        ReadEntryStairs(r, tag);
        if (!r.ReadBoolean()) return;
        var tally = new IslandTally();
        int[] counts = new int[IslandTally.CountFields];
        for (int i = 0; i < counts.Length; i++) counts[i] = r.ReadInt32();
        tally.Counts = counts;
        n = Count(r, 5);
        for (int i = 0; i < n; i++) tally.Reasons[r.ReadString()] = r.ReadInt32();
        if (!s_islandTallies.TryAdd(tag, tally)) throw new InvalidOperationException($"island {tag} already has a tally");
    }

    /// <summary>Hidden island <paramref name="tag"/>'s crossings in the order it stored them, each whole (every field, its ends and
    /// their deck flights with their plans: CheckpointCodec.WriteFields), for its checkpoint (<see cref="IslandImage"/>). What
    /// later roads keep clear of them (its laid decks, its viaducts' ends and the cells under them) is not written: it is
    /// measured again from them as they are read back (<see cref="ReadIslandCrossings"/>).</summary>
    internal static void WriteIslandCrossings(BinaryWriter w, int tag)
    {
        List<RoadCrossing> mine;
        lock (m_recordGate) mine = m_roadCrossings.FindAll(c => c.Island == tag);
        w.Write(mine.Count);
        foreach (RoadCrossing c in mine) WriteFields(w, c);
    }

    /// <summary>Hidden island <paramref name="tag"/>'s crossings read back (<see cref="WriteIslandCrossings"/>) where it has none,
    /// and what later roads keep clear of them measured again under its tag by the one owner, as a loaded network's are
    /// (<see cref="KeepClearOfViaducts"/>: its laid decks, its viaducts' ends and clearance, the cells under its decks). On the
    /// island's thread (IslandImage.Restore), before its routing resumes.</summary>
    internal static void ReadIslandCrossings(BinaryReader r, int tag, RoadRules rules)
    {
        int n = Count(r, 1);
        var mine = new List<RoadCrossing>(n);
        for (int i = 0; i < n; i++)
        {
            RoadCrossing c = ReadFields<RoadCrossing>(r);
            if (c.Island != tag) throw new InvalidDataException($"island {tag}'s image holds a crossing of island {c.Island}");
            mine.Add(c);
        }
        lock (m_recordGate)
        {
            if (m_roadCrossings.Exists(c => c.Island == tag)) throw new InvalidOperationException($"island {tag} already has crossings");
            m_roadCrossings.AddRange(mine);
        }
        if (mine.Count > 0) CrossIslandReads.On(tag, () => { KeepClearOfViaducts(mine, rules); return true; });
    }

    private static void WriteKey(BinaryWriter w, (float, float) key) { w.Write(key.Item1); w.Write(key.Item2); }
    private static (float, float) ReadKey(BinaryReader r) => (r.ReadSingle(), r.ReadSingle());
}
