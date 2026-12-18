using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static ProceduralRoads.CheckpointCodec;

namespace ProceduralRoads;

public static partial class RoadSpatialGrid
{
    /// <summary>
    /// Hidden island <paramref name="tag"/>'s share of the grid, for its checkpoint (<see cref="IslandImage"/>): every point it
    /// stored, cell by cell in cell order and in each cell in the order stored (a point filed in several cells once in each, as
    /// stored), every field as it stands (a point it raised since, at its new height); its laid roads in the order laid, each in
    /// the phase it was laid in (<see cref="LaidRoad.Phase"/>, the laid order's); and its committed length so far. The island's thread between two of its steps, or
    /// the main thread with its worker drained.
    /// </summary>
    internal static void WriteIsland(BinaryWriter w, int tag)
    {
        var cells = new List<(Vector2i cell, List<RoadPoint> points)>();
        float? staged;
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (var entry in m_roadPoints)
            {
                List<RoadPoint>? own = null;
                foreach (RoadPoint rp in entry.Value)
                    if (rp.island == tag) (own ??= new List<RoadPoint>()).Add(rp);
                if (own != null) cells.Add((entry.Key, own));
            }
            staged = s_stagedLength.TryGetValue(tag, out float length) ? length : null;
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        cells.Sort((a, b) => a.cell.x != b.cell.x ? a.cell.x.CompareTo(b.cell.x) : a.cell.y.CompareTo(b.cell.y));
        w.Write(cells.Count);
        foreach (var (cell, points) in cells)
        {
            w.Write(cell.x); w.Write(cell.y); w.Write(points.Count);
            foreach (RoadPoint rp in points) WritePoint(w, rp);
        }
        w.Write(staged.HasValue); if (staged is float s) w.Write(s);

        var laid = new List<LaidRoad>();
        lock (m_recordGate) foreach (LaidRoad road in s_laid) if (road.Island == tag) laid.Add(road);
        w.Write(laid.Count);
        foreach (LaidRoad road in laid)
        {
            w.Write(road.Phase);
            WriteOptional(w, road.Label);
            w.Write(road.Manual); w.Write(road.Length);
            w.Write(road.Pieces.Length);
            foreach (Vector2[] piece in road.Pieces) { w.Write(piece.Length); foreach (Vector2 p in piece) WriteVector2(w, p); }
        }
    }

    /// <summary>
    /// Hidden island <paramref name="tag"/>'s share of the grid read back (<see cref="WriteIsland"/>) into a grid holding none of
    /// it: its points appended to their cells, its laid roads laid now in their order, each in the phase it was laid in (the
    /// laid order's), its committed length staged as it was. On the island's thread
    /// (IslandImage.Restore), before its routing resumes. A grid already holding any of the island is refused: the image is the
    /// island's whole share, never merged.
    /// </summary>
    internal static void ReadIsland(BinaryReader r, int tag)
    {
        if (!CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not hidden: only an island built out of sight is restored");
        var into = new Dictionary<Vector2i, List<RoadPoint>>();
        int n = Count(r, 12);
        for (int i = 0; i < n; i++)
        {
            var cell = new Vector2i(r.ReadInt32(), r.ReadInt32());
            int m = Count(r, PointBytes);
            if (into.ContainsKey(cell)) throw new InvalidDataException($"island image names cell {cell} twice");
            var points = new List<RoadPoint>(m);
            for (int k = 0; k < m; k++) { RoadPoint rp = ReadPoint(r); rp.island = tag; points.Add(rp); }
            into.Add(cell, points);
        }
        float? staged = r.ReadBoolean() ? r.ReadSingle() : null;
        n = Count(r, 18);
        var laid = new List<(int phase, string? label, bool manual, float length, Vector2[][] pieces)>(n);
        for (int i = 0; i < n; i++)
        {
            int phase = r.ReadInt32();
            string? label = ReadOptional(r);
            bool manual = r.ReadBoolean();
            float length = r.ReadSingle();
            var pieces = new Vector2[Count(r, 4)][];
            for (int k = 0; k < pieces.Length; k++)
            {
                pieces[k] = new Vector2[Count(r, 8)];
                for (int j = 0; j < pieces[k].Length; j++) pieces[k][j] = ReadVector2(r);
            }
            if (phase < 0 || laid.Count > 0 && phase < laid[laid.Count - 1].phase) throw new InvalidDataException($"island image laid road {i} in phase {phase}, out of the laid order");
            laid.Add((phase, label, manual, length, pieces));
        }

        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (RoadPoint[] cell in m_roadPoints.Values)
                if (Array.Exists(cell, rp => rp.island == tag)) throw new InvalidOperationException($"island {tag} already has road points: an image is restored into a grid holding none of it");
            if (s_stagedLength.ContainsKey(tag)) throw new InvalidOperationException($"island {tag} already has a staged length");
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        lock (m_recordGate)
        {
            if (s_laid.Exists(road => road.Island == tag)) throw new InvalidOperationException($"island {tag} already has laid roads");
            if (laid.Count > 0)
            {
                // Each in the phase it was laid in, so the laid order is the one the island built without a stop gives (the save's
                // turn carried on: ResumeLaying); the island lays on in its last road's turn where that is the record's latest.
                foreach (var road in laid) AddLaid(new LaidRoad(road.pieces, tag, road.phase, tag, road.label, road.manual, road.length));
                int last = laid[laid.Count - 1].phase;
                if (last >= s_laidPhase) { s_laidPhase = last; s_laidPhaseIslands = true; }
            }
        }
        if (into.Count > 0) MergePoints(into);
        if (staged is float s)
        {
            m_roadCacheLock.EnterWriteLock();
            try { s_stagedLength[tag] = s; }
            finally { m_roadCacheLock.ExitWriteLock(); }
        }
    }

    /// <summary>The bytes one point takes in an island image (<see cref="WritePoint"/>).</summary>
    private const int PointBytes = 8 + 4 + 4 + 4 + 1 + 4 + 1 + 1 + 8 + 8 + 1 + 1;

    private static void WritePoint(BinaryWriter w, in RoadPoint rp)
    {
        WriteVector2(w, rp.p); w.Write(rp.w); w.Write(rp.w2); w.Write(rp.h);
        w.Write(rp.paintOnly); w.Write(rp.addition); w.Write(rp.cutOnly); w.Write(rp.intoLocation);
        WriteVector2(w, rp.location); WriteVector2(w, rp.savedLocation);
        w.Write(rp.unpainted); w.Write(rp.mound);
    }

    private static RoadPoint ReadPoint(BinaryReader r)
    {
        var rp = new RoadPoint { p = ReadVector2(r), w = r.ReadSingle(), w2 = r.ReadSingle(), h = r.ReadSingle() };
        rp.paintOnly = r.ReadBoolean(); rp.addition = r.ReadInt32(); rp.cutOnly = r.ReadBoolean(); rp.intoLocation = r.ReadBoolean();
        rp.location = ReadVector2(r); rp.savedLocation = ReadVector2(r);
        rp.unpainted = r.ReadBoolean(); rp.mound = r.ReadBoolean();
        return rp;
    }
}
