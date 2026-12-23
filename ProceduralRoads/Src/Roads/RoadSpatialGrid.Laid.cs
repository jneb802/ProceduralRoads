using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Each road as it was stored, its pieces in travel order: what the ridge and trench judge reads of a road already laid
/// where a new road meets it (RoadRidges.Joined, <see cref="JoinedAt"/>), and what the offline gate judges each stored road
/// by. The grid's points carry no road; this is the one record of which stored points are one road, and in what order.
/// Positions only: heights are read from the grid as they stand when asked (<see cref="StoredAt"/>, an append's raise
/// included). Kept for this network's life (<see cref="Clear"/>): saved with the network (<see cref="SerializeLaid"/>) and read
/// back when it loads (<see cref="LoadLaid"/>), so a road added to a loaded network (a manual road) is judged against the roads
/// it meets as on the session that laid them.
/// </summary>
public static partial class RoadSpatialGrid
{
    internal sealed class LaidRoad
    {
        /// <summary>Its pieces in travel order, each its points as stored; empty where a piece is not judged as road (a ford
        /// painted on its bed: RoadRidges reads it as a gap).</summary>
        public readonly Vector2[][] Pieces;
        /// <summary>Which island's work it is to the islands that read it now (CrossIslandReads: a load leaves it untagged, a
        /// kept network is tagged <see cref="CrossIslandReads.Kept"/>).</summary>
        public readonly int Island;
        /// <summary>Which turn of the network's laying it was laid in (<see cref="LaidBefore"/>): untagged roads and the roads the
        /// islands lay side by side take turns, each turn a phase. Saved and loaded with it.</summary>
        public readonly int Phase;
        /// <summary>The island that laid it (0: untagged), its place in its phase (<see cref="LaidBefore"/>): what its tag was as it
        /// was laid, kept through a save, a load and a retag (<see cref="ForgetOn"/>), so the laid order is the same on a network
        /// read back as on the session that laid it.</summary>
        public readonly int LaidBy;
        public readonly string? Label;
        /// <summary>Whether a player asked for it (road_path, road_mark build, road_connect: ManualRoads): road_regen_islands never
        /// drops it (IslandRegenPlan.Classify keeps its island).</summary>
        public readonly bool Manual;
        /// <summary>The metres its commits added to the network's committed length (<see cref="CommitRoad"/>'s and
        /// <see cref="CommitAppend"/>'s return): what the network's length is summed from again when roads are forgotten
        /// (<see cref="ForgetOn"/>, <see cref="KeptLength"/>).</summary>
        public readonly float Length;
        public LaidRoad(Vector2[][] pieces, int island, int phase, int order, string? label, bool manual, float length)
        { Pieces = pieces; Island = island; Phase = phase; LaidBy = order; Label = label; Manual = manual; Length = length; }
    }

    /// <summary>Whether the record holds every road the network's committed length was added from: false once a save's record
    /// could not be read or was not there (<see cref="ForgetUnreadLaid"/>, <see cref="LoadLaid"/>), so a length summed from it
    /// would miss roads. Under <see cref="m_recordGate"/>.</summary>
    private static bool s_laidCoversLength = true;

    /// <summary>The network's committed length as the kept record sums it (<see cref="LaidRoad.Length"/>, in the laid order,
    /// <see cref="LaidBefore"/>), or null where the record does not cover it (<see cref="s_laidCoversLength"/>). Under
    /// <see cref="m_recordGate"/>.</summary>
    private static float? KeptLength()
    {
        if (!s_laidCoversLength) return null;
        var order = new List<int>(s_laid.Count);
        for (int r = 0; r < s_laid.Count; r++) order.Add(r);
        order.Sort(LaidBefore);
        float? length = 0f;
        foreach (int r in order)
            if (!CrossIslandReads.IsHidden(s_laid[r].Island)) length = AddCommittedLength(length, s_laid[r].Length);
        return length;
    }

    /// <summary>The phase the next road is laid in (<see cref="LaidRoad.Phase"/>), and whether it is the islands' turn (roads laid
    /// on island workers) or untagged roads'. Under <see cref="m_recordGate"/>.</summary>
    private static int s_laidPhase;
    private static bool s_laidPhaseIslands;

    private static readonly List<LaidRoad> s_laid = new();
    /// <summary>Every laid road's points by cell of <see cref="RoadRidges.Link"/> metres: (road, piece, index).</summary>
    private static readonly Dictionary<(int, int), List<(int road, int piece, int index)>> s_laidCells = new();

    /// <summary>Lazy 64 m spatial bucket index over non-manual generated laid vertices for fast chain-depth checks.</summary>
    private const float GeneratedBucketSize = 64f;
    private sealed class GeneratedVertexIndex
    {
        public readonly Dictionary<(int, int), Vector2[]> Buckets;
        public readonly int MinX, MaxX, MinZ, MaxZ;
        public GeneratedVertexIndex(Dictionary<(int, int), Vector2[]> buckets, int minX, int maxX, int minZ, int maxZ)
        { Buckets = buckets; MinX = minX; MaxX = maxX; MinZ = minZ; MaxZ = maxZ; }
    }
    private static GeneratedVertexIndex? s_generatedIndex;

    private static (int, int) LaidCell(Vector2 p) => (Mathf.FloorToInt(p.x / RoadRidges.Link), Mathf.FloorToInt(p.y / RoadRidges.Link));

    /// <summary>Records a road as stored: <paramref name="line"/>, its pieces in travel order (RoadNetworkGenerator.InTravelOrder
    /// of what it committed), on this thread's island; <paramref name="manual"/> for a road a player asked for;
    /// <paramref name="committed"/>, the metres its commits added to the network's committed length (<see cref="CommitRoad"/>'s
    /// returns, <see cref="CommitAppend"/>'s; 0 for a record with no commit of its own). Returns its number.</summary>
    internal static int RecordLaid(IReadOnlyList<PlannedPath> line, string? label = null, bool manual = false, float committed = 0f)
    {
        if (!ManualRoadDraft.IsFinite(committed) || committed < 0) throw new System.ArgumentException("Invalid committed path length.");
        var pieces = new Vector2[line.Count][];
        for (int k = 0; k < line.Count; k++)
            pieces[k] = line[k].FollowTerrain || line[k].Mound ? System.Array.Empty<Vector2>() : line[k].Points.ToArray();
        int island = CrossIslandReads.Tag;
        lock (m_recordGate)
        {
            // A road laid in the other kind's turn starts a new phase: the islands' roads laid between two untagged roads are
            // one phase, whichever island laid first.
            if (s_laid.Count > 0 && (island != 0) != s_laidPhaseIslands) s_laidPhase++;
            s_laidPhaseIslands = island != 0;
            return AddLaid(new LaidRoad(pieces, island, s_laidPhase, island, label, manual, committed));
        }
    }

    /// <summary>
    /// The laid order, the one order every reader of the record goes by (<see cref="SerializeLaid"/>, <see cref="Branches"/> and
    /// its <c>before</c>): negative where road <paramref name="a"/> was laid before road <paramref name="b"/>, positive after, 0
    /// for the same road. Roads are laid in phases (<see cref="LaidRoad.Phase"/>): untagged roads (laid off an island worker: a
    /// manual road, one laid on a loaded network) in the order they were laid, and the roads the islands lay side by side, island
    /// by island in island number order, each island's in its own order. How the islands' laying interleaved is not the
    /// network's, so it is not in the order. A save keeps each road's phase and island (<see cref="LaidRoad.LaidBy"/>), and a load
    /// reads the roads back in this order, untagged, with them: the order is kept, and a staged queue resumed from the save lays
    /// its islands' roads where the queue built without a stop lays them (<see cref="ResumeLaying"/>).
    /// Under <see cref="m_recordGate"/>.
    /// </summary>
    private static int LaidBefore(int a, int b)
    {
        LaidRoad x = s_laid[a], y = s_laid[b];
        if (x.Phase != y.Phase) return x.Phase.CompareTo(y.Phase);
        if (x.LaidBy != y.LaidBy) return x.LaidBy.CompareTo(y.LaidBy);
        return a.CompareTo(b);
    }

    /// <summary>Adds <paramref name="laid"/> to the record and its points to their cells; returns its number. Under
    /// <see cref="m_recordGate"/>.</summary>
    private static int AddLaid(LaidRoad laid)
    {
        int road = s_laid.Count;
        s_laid.Add(laid);
        s_laidCount = s_laid.Count;
        if (!laid.Manual) s_generatedIndex = null;
        for (int k = 0; k < laid.Pieces.Length; k++)
            for (int i = 0; i < laid.Pieces[k].Length; i++)
            {
                var cell = LaidCell(laid.Pieces[k][i]);
                if (!s_laidCells.TryGetValue(cell, out var list)) s_laidCells[cell] = list = new List<(int, int, int)>();
                list.Add((road, k, i));
            }
        return road;
    }

    /// <summary>The roads <paramref name="view"/> sees, in the laid order (<see cref="LaidBefore"/>): the published record's
    /// for a reader off a worker (an island hidden while it builds left out before anything is numbered). Under
    /// <see cref="m_recordGate"/>.</summary>
    private static List<int> SeenLaidOrder(CrossIslandReads.View view)
    {
        List<int> order = SeenLaid(view);
        order.Sort(LaidBefore);
        return order;
    }

    /// <summary>The roads <paramref name="view"/> sees, in the record's own order (the offline gate's numbering,
    /// <see cref="LaidCount"/>, <see cref="LaidRoadAt"/>). Under <see cref="m_recordGate"/>.</summary>
    private static List<int> SeenLaid(CrossIslandReads.View view)
    {
        var seen = new List<int>(s_laid.Count);
        for (int r = 0; r < s_laid.Count; r++)
            if (view.SeesAll || view.Sees(s_laid[r].Island)) seen.Add(r);
        return seen;
    }

    /// <summary>2: each road says whether a player asked for it (<see cref="LaidRoad.Manual"/>). 3: and its committed length
    /// (<see cref="LaidRoad.Length"/>). 4: and its phase and the island that laid it (<see cref="LaidRoad.Phase"/>,
    /// <see cref="LaidRoad.LaidBy"/>).</summary>
    private const int LaidFormat = 4;

    /// <summary>The record as a save keeps it (RoadNetworkPersistence): per road its label, whether it is manual, its committed length, its phase and the island that laid it, and its pieces' points, in the laid
    /// order (<see cref="LaidBefore"/>), so a load reads them back in it and a new road meets them in the same order as on the
    /// session that laid them. The stored road points keep no road nor which point follows which, so the record is
    /// saved as its own, as the pitches are (RoadPitches.Serialize).</summary>
    internal static byte[] SerializeLaid()
    {
        using var ms = new System.IO.MemoryStream();
        using (var writer = new System.IO.BinaryWriter(ms))
        {
            writer.Write(LaidFormat);
            CrossIslandReads.View view = CrossIslandReads.Capture();
            lock (m_recordGate)
            {
                List<int> order = SeenLaidOrder(view);
                writer.Write(order.Count);
                foreach (int r in order)
                {
                    LaidRoad laid = s_laid[r];
                    writer.Write(laid.Label != null);
                    if (laid.Label != null) writer.Write(laid.Label);
                    writer.Write(laid.Manual);
                    writer.Write(laid.Length);
                    writer.Write(laid.Phase);
                    writer.Write(laid.LaidBy);
                    writer.Write(laid.Pieces.Length);
                    foreach (Vector2[] piece in laid.Pieces)
                    {
                        writer.Write(piece.Length);
                        foreach (Vector2 p in piece) { writer.Write(p.x); writer.Write(p.y); }
                    }
                }
            }
        }
        return ms.ToArray();
    }

    /// <summary>The record read from a save (<see cref="SerializeLaid"/>), in place of any held: untagged, as the network it
    /// belongs to is once loaded (CrossIslandReads), numbered in the laid order it was saved in, each road with its phase and the
    /// island that laid it (another order refused). What is laid on the loaded network comes after them, in a turn of its own,
    /// unless a staged queue resumed from the save carries on its islands' turn (<see cref="ResumeLaying"/>). None for no record
    /// (a network a released build saved, or one sent to a client, which judges no road).</summary>
    internal static void LoadLaid(byte[]? data)
    {
        var read = new List<LaidRoad>();
        if (data != null && data.Length > 0)
        {
            using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(data));
            int format = reader.ReadInt32();
            if (format != LaidFormat) throw new System.IO.InvalidDataException($"laid roads record format {format}, this build reads {LaidFormat}");
            int count = reader.ReadInt32();
            CheckCount(reader, count, sizeof(bool) * 2 + sizeof(float) + sizeof(int) * 3, "laid roads");
            for (int r = 0; r < count; r++)
            {
                string? label = reader.ReadBoolean() ? reader.ReadString() : null;
                bool manual = reader.ReadBoolean();
                float length = reader.ReadSingle();
                if (!ManualRoadDraft.IsFinite(length) || length < 0) throw new System.IO.InvalidDataException($"a laid road's committed length {length} m");
                int phase = reader.ReadInt32(), order = reader.ReadInt32();
                if (phase < 0 || order < 0) throw new System.IO.InvalidDataException($"a laid road in phase {phase} of island {order}");
                if (read.Count > 0 && (phase < read[read.Count - 1].Phase || phase == read[read.Count - 1].Phase && order < read[read.Count - 1].LaidBy))
                    throw new System.IO.InvalidDataException($"laid road {r} (phase {phase}, island {order}) out of the laid order");
                int n = reader.ReadInt32();
                CheckCount(reader, n, sizeof(int), "pieces in a laid road");
                var pieces = new Vector2[n][];
                for (int k = 0; k < n; k++)
                {
                    int m = reader.ReadInt32();
                    CheckCount(reader, m, sizeof(float) * 2, "points in a laid piece");
                    pieces[k] = new Vector2[m];
                    for (int i = 0; i < m; i++)
                    {
                        var p = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                        if (!RoadConstants.InWorld(p)) throw new System.IO.InvalidDataException($"a laid road point at ({p.x}, {p.y}) outside the world");
                        pieces[k][i] = p;
                    }
                }
                read.Add(new LaidRoad(pieces, 0, phase, order, label, manual, length));
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new System.IO.InvalidDataException($"{reader.BaseStream.Length - reader.BaseStream.Position} byte(s) left over after the laid roads");
        }
        lock (m_recordGate)
        {
            ClearLaid();
            foreach (LaidRoad laid in read) AddLaid(laid);
            // The next road laid comes after every road read: a turn of its own, whichever kind lays it (RecordLaid moves on from
            // an untagged turn when an island lays).
            if (read.Count > 0) s_laidPhase = read[read.Count - 1].Phase + 1;
            // No record (a released build's network, a client's): the network's length, if known, was added from roads it lacks.
            s_laidCoversLength = data != null && data.Length > 0;
        }
    }

    /// <summary>
    /// A staged queue resumed from a save (RoadNetworkGenerator.KeepLoadedNetworkApart) carries on the turn the save's last
    /// roads were laid in: where they are the islands' (an island published before the save), the islands it builds now lay
    /// theirs in that turn, each in its island's place among them (<see cref="LaidBefore"/>), as the queue built without a stop
    /// lays them; where they are untagged, the islands' turn starts after them, as it would have. After the save's record is
    /// loaded (<see cref="LoadLaid"/>), before any road is laid. Main thread, no worker running.
    /// </summary>
    internal static void ResumeLaying()
    {
        lock (m_recordGate)
        {
            if (s_laid.Count == 0) return;
            LaidRoad last = s_laid[s_laid.Count - 1];
            s_laidPhase = last.Phase;
            s_laidPhaseIslands = last.LaidBy != 0;
        }
    }

    /// <summary>The record as it stands, to take back to (<see cref="TakeBackLaid"/>): how many roads, and the phase the next is laid in.</summary>
    internal readonly record struct LaidMark(int Count, int Phase, bool PhaseIslands);

    /// <summary>The record now (<see cref="LaidMark"/>).</summary>
    internal static LaidMark LaidNow() { lock (m_recordGate) return new LaidMark(s_laid.Count, s_laidPhase, s_laidPhaseIslands); }

    /// <summary>Every road recorded since <paramref name="mark"/> taken back, with its points' cells and the phase as it was: a
    /// manual road refused after its points went in (RoadNetworkGenerator.AppendManualRoad). Main thread, nothing laid between.</summary>
    internal static void TakeBackLaid(LaidMark mark)
    {
        lock (m_recordGate)
        {
            if (s_laid.Count < mark.Count) throw new System.InvalidOperationException("The laid roads record was cleared after its mark.");
            if (s_laid.Count == mark.Count) return;
            s_laid.RemoveRange(mark.Count, s_laid.Count - mark.Count);
            s_laidCount = s_laid.Count;
            s_generatedIndex = null;
            var emptied = new List<(int, int)>();
            foreach (var cell in s_laidCells)
            {
                cell.Value.RemoveAll(e => e.road >= mark.Count);
                if (cell.Value.Count == 0) emptied.Add(cell.Key);
            }
            foreach (var cell in emptied) s_laidCells.Remove(cell);
            s_laidPhase = mark.Phase; s_laidPhaseIslands = mark.PhaseIslands;
        }
    }

    /// <summary>Removes the manual laid road with <paramref name="label"/> (called by <see cref="RoadNetworkCommitLog.TryRevertCommit"/>)
    /// and re-indexes <see cref="s_laidCells"/> cleanly.</summary>
    internal static bool ForgetLaidByLabel(string label)
    {
        if (string.IsNullOrEmpty(label)) return false;
        lock (m_recordGate)
        {
            int idx = -1;
            for (int i = s_laid.Count - 1; i >= 0; i--)
                if (s_laid[i].Manual && s_laid[i].Label == label) { idx = i; break; }
            if (idx < 0) return false;
            var remaining = new List<LaidRoad>(s_laid.Count - 1);
            for (int i = 0; i < s_laid.Count; i++)
                if (i != idx) remaining.Add(s_laid[i]);
            s_laid.Clear();
            s_laidCells.Clear();
            s_laidCount = 0;
            s_generatedIndex = null;
            foreach (LaidRoad r in remaining) AddLaid(r);
            return true;
        }
    }

    /// <summary>A save's record that could not be read (RoadNetworkPersistence.ReadOrKeep): none held, as <see cref="ClearLaid"/>,
    /// and the network's committed length no longer summed from it (<see cref="s_laidCoversLength"/>).</summary>
    internal static void ForgetUnreadLaid()
    {
        lock (m_recordGate) { ClearLaid(); s_laidCoversLength = false; }
    }

    /// <summary>A count read from a record is no more than the bytes left in it can hold at <paramref name="bytesPerEntry"/> each, and
    /// not negative: a corrupt count makes the record unreadable (RoadNetworkPersistence.ReadOrKeep), never an allocation of its size.</summary>
    internal static void CheckCount(System.IO.BinaryReader reader, int count, int bytesPerEntry, string what)
    {
        long left = reader.BaseStream.Length - reader.BaseStream.Position;
        if (count < 0 || (long)count * bytesPerEntry > left)
            throw new System.IO.InvalidDataException($"{count} {what} with {left} byte(s) left in the record");
    }

    /// <summary>How many roads are recorded as laid (<see cref="RecordLaid"/>): read by the offline gate (its routes and ridge
    /// judge, by reflection), never by the mod.</summary>
    internal static int LaidCount
    {
        get { CrossIslandReads.View view = CrossIslandReads.Capture(); lock (m_recordGate) return view.SeesAll ? s_laid.Count : SeenLaid(view).Count; }
    }

    /// <summary>
    /// Distance in metres from <paramref name="point"/> to the nearest original generated (non-manual) laid road point.
    /// Uses a lazy 64 m spatial bucket index queried lock-free via expanding rings once built.
    /// Returns false when no non-manual laid road exists in the record (e.g. a world with no generated roads or a client
    /// without the laid-road ledger). Used by <see cref="PlayerRoadPolicy"/> to enforce <c>MaxChainDepthFromGenerated</c>.
    /// </summary>
    internal static bool TryDistanceToGeneratedRoad(Vector2 point, out float distance) =>
        TryDistanceToGeneratedRoadBounded(point, out distance, float.PositiveInfinity);

    internal static bool TryDistanceToGeneratedRoadBounded(Vector2 point, out float distance, float maxSearchRadius)
    {
        distance = float.PositiveInfinity;
        CrossIslandReads.View view = CrossIslandReads.Capture();
        if (view.SeesAll)
        {
            GeneratedVertexIndex index;
            lock (m_recordGate)
            {
                index = s_generatedIndex ??= BuildGeneratedVertexIndexLocked();
            }
            if (index.Buckets.Count == 0) return false;
            return TryQueryGeneratedIndex(index, point, maxSearchRadius, out distance);
        }

        // Hidden staged-island view: filter by visible islands directly under lock.
        float bestSq = float.PositiveInfinity;
        bool found = false;
        lock (m_recordGate)
        {
            for (int r = 0; r < s_laid.Count; r++)
            {
                LaidRoad laid = s_laid[r];
                if (laid.Manual || !view.Sees(laid.Island)) continue;
                for (int k = 0; k < laid.Pieces.Length; k++)
                {
                    Vector2[] piece = laid.Pieces[k];
                    for (int i = 0; i < piece.Length; i++)
                    {
                        float dSq = (piece[i] - point).sqrMagnitude;
                        if (dSq < bestSq) { bestSq = dSq; found = true; }
                    }
                }
            }
        }
        if (!found) return false;
        distance = Mathf.Sqrt(bestSq);
        return true;
    }

    private static GeneratedVertexIndex BuildGeneratedVertexIndexLocked()
    {
        var temp = new Dictionary<(int, int), List<Vector2>>();
        int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
        for (int r = 0; r < s_laid.Count; r++)
        {
            LaidRoad laid = s_laid[r];
            if (laid.Manual) continue;
            for (int k = 0; k < laid.Pieces.Length; k++)
            {
                Vector2[] piece = laid.Pieces[k];
                for (int i = 0; i < piece.Length; i++)
                {
                    Vector2 v = piece[i];
                    int cx = Mathf.FloorToInt(v.x / GeneratedBucketSize);
                    int cz = Mathf.FloorToInt(v.y / GeneratedBucketSize);
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cz < minZ) minZ = cz;
                    if (cz > maxZ) maxZ = cz;
                    var key = (cx, cz);
                    if (!temp.TryGetValue(key, out var list))
                        temp[key] = list = new List<Vector2>();
                    list.Add(v);
                }
            }
        }
        var frozen = new Dictionary<(int, int), Vector2[]>(temp.Count);
        foreach (var kv in temp)
            frozen[kv.Key] = kv.Value.ToArray();
        return new GeneratedVertexIndex(frozen, minX, maxX, minZ, maxZ);
    }

    private static bool TryQueryGeneratedIndex(GeneratedVertexIndex index, Vector2 point, float maxSearchRadius, out float distance)
    {
        int cx = Mathf.FloorToInt(point.x / GeneratedBucketSize);
        int cz = Mathf.FloorToInt(point.y / GeneratedBucketSize);
        int maxDistToBounds = System.Math.Max(
            System.Math.Max(System.Math.Abs(cx - index.MinX), System.Math.Abs(cx - index.MaxX)),
            System.Math.Max(System.Math.Abs(cz - index.MinZ), System.Math.Abs(cz - index.MaxZ)));
        int maxRing = float.IsPositiveInfinity(maxSearchRadius)
            ? maxDistToBounds
            : System.Math.Min(maxDistToBounds, Mathf.CeilToInt(maxSearchRadius / GeneratedBucketSize) + 1);

        float bestSq = float.PositiveInfinity;
        bool found = false;
        for (int ring = 0; ring <= maxRing; ring++)
        {
            if (found)
            {
                float minPossibleDist = (ring - 1) * GeneratedBucketSize;
                if (minPossibleDist * minPossibleDist > bestSq) break;
            }
            int xLo = System.Math.Max(cx - ring, index.MinX);
            int xHi = System.Math.Min(cx + ring, index.MaxX);
            int zLo = System.Math.Max(cz - ring, index.MinZ);
            int zHi = System.Math.Min(cz + ring, index.MaxZ);
            if (xLo > xHi || zLo > zHi) continue;

            for (int bx = xLo; bx <= xHi; bx++)
            {
                bool onXEdge = ring == 0 || bx == cx - ring || bx == cx + ring;
                if (onXEdge)
                {
                    for (int bz = zLo; bz <= zHi; bz++)
                    {
                        if (!index.Buckets.TryGetValue((bx, bz), out Vector2[]? pts) || pts == null) continue;
                        for (int i = 0; i < pts.Length; i++)
                        {
                            float dSq = (pts[i] - point).sqrMagnitude;
                            if (dSq < bestSq) { bestSq = dSq; found = true; }
                        }
                    }
                }
                else
                {
                    int topZ = cz + ring;
                    if (topZ >= zLo && topZ <= zHi && index.Buckets.TryGetValue((bx, topZ), out Vector2[]? topPts) && topPts != null)
                    {
                        for (int i = 0; i < topPts.Length; i++)
                        {
                            float dSq = (topPts[i] - point).sqrMagnitude;
                            if (dSq < bestSq) { bestSq = dSq; found = true; }
                        }
                    }
                    int botZ = cz - ring;
                    if (botZ >= zLo && botZ <= zHi && index.Buckets.TryGetValue((bx, botZ), out Vector2[]? botPts) && botPts != null)
                    {
                        for (int i = 0; i < botPts.Length; i++)
                        {
                            float dSq = (botPts[i] - point).sqrMagnitude;
                            if (dSq < bestSq) { bestSq = dSq; found = true; }
                        }
                    }
                }
            }
        }
        if (!found)
        {
            distance = float.PositiveInfinity;
            return false;
        }
        distance = Mathf.Sqrt(bestSq);
        return true;
    }

    /// <summary>Laid road <paramref name="road"/> of those this thread sees: its label and its pieces' points in travel order
    /// (the offline gate's routes).</summary>
    internal static (string? label, IReadOnlyList<Vector2[]> pieces) LaidRoadAt(int road)
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        lock (m_recordGate)
        {
            int r = view.SeesAll ? road : SeenLaid(view)[road];
            return (s_laid[r].Label, s_laid[r].Pieces);
        }
    }

    /// <summary>One laid road as another owner reads it (<see cref="ReadLaidRoads"/>).</summary>
    public readonly struct LaidRoadRead
    {
        /// <summary>Its place in the laid order (<see cref="LaidBefore"/>, the order a save keeps): the same before and after a
        /// load.</summary>
        public readonly int Road;
        /// <summary>Its label as it was laid (the road's own, a manual road's "Manual road N"); null for none.</summary>
        public readonly string? Label;
        /// <summary>Its pieces in travel order, each its points in travel order: x and z as stored, y the surface height the
        /// network stores for the point now (<see cref="StoredAt"/>: the height the terrain writer levels to, an append's raise
        /// included), NaN where the point is no longer stored as road. A piece not judged as road (a ford painted on its bed, a
        /// mound) is empty.</summary>
        public readonly IReadOnlyList<Vector3[]> Pieces;
        /// <summary>Whether a player asked for it (<see cref="LaidRoad.Manual"/>).</summary>
        public readonly bool Manual;
        /// <summary>The metres its commits added to the network's committed length (<see cref="LaidRoad.Length"/>).</summary>
        public readonly float Length;
        public LaidRoadRead(int road, string? label, IReadOnlyList<Vector3[]> pieces, bool manual = false, float length = 0f)
        { Road = road; Label = label; Pieces = pieces; Manual = manual; Length = length; }
    }

    /// <summary>
    /// Every laid road, in the laid order: which stored points are one road (its identity), in which order, at which heights.
    /// Read from the one record (<see cref="RecordLaid"/>, saved and loaded with the network) and the grid as they stand when
    /// asked; nothing is kept or copied between reads. On the peer that holds the network: a client is sent the stored points,
    /// not this record, and reads none. Main thread, or any thread outside a generation.
    /// </summary>
    public static List<LaidRoadRead> ReadLaidRoads()
    {
        var laid = new List<LaidRoad>();
        CrossIslandReads.View view = CrossIslandReads.Capture();
        lock (m_recordGate)
            foreach (int r in SeenLaidOrder(view)) laid.Add(s_laid[r]);
        var roads = new List<LaidRoadRead>(laid.Count);
        var at = new Vector2[1];
        for (int r = 0; r < laid.Count; r++)
        {
            var pieces = new Vector3[laid[r].Pieces.Length][];
            for (int k = 0; k < pieces.Length; k++)
            {
                Vector2[] piece = laid[r].Pieces[k];
                pieces[k] = new Vector3[piece.Length];
                for (int i = 0; i < piece.Length; i++)
                {
                    at[0] = piece[i];
                    float h = StoredAt(at) is RoadPoint[] stored ? stored[0].h : float.NaN;
                    pieces[k][i] = new Vector3(piece[i].x, h, piece[i].y);
                }
            }
            roads.Add(new LaidRoadRead(r, laid[r].Label, pieces, laid[r].Manual, laid[r].Length));
        }
        return roads;
    }

    /// <summary>
    /// The laid roads a road meets at the ends of its runs (RoadRidges.Joined; RoadRidges.Runs of <paramref name="walked"/>, its
    /// pieces in travel order: a road that rides a laid road between two of its pieces meets it at both): where a run's first
    /// point or its last lies within <see cref="RoadRidges.Link"/> (RoadRidges.Find's own joining
    /// distance) of a laid road this island sees, that road's stored stretch from its point nearest the junction, each way
    /// along it, out to <see cref="RoadRidges.JoinedReach"/> (on into its next or previous piece where that one joins within
    /// <see cref="RoadRidges.Link"/>, as RoadRidges.Join joins them), at its heights as stored now; a stretch stops at a point
    /// no longer stored as road. The roads met are read in the laid order (<see cref="LaidBefore"/>), the same on the session that
    /// laid them as on the network loaded from its save. <paramref name="before"/>: only the roads laid before this one, in the
    /// laid order, are read (the offline gate judging each stored road as the mod judged it, against the roads laid before it).
    /// </summary>
    internal static RoadRidges.Joined JoinedAt(IReadOnlyList<PlannedPath> walked, int before = int.MaxValue)
    {
        var runs = new List<RoadRidges.Joined.Run>();
        foreach (var (from, to) in RoadRidges.Runs(walked))
        {
            var atStart = new List<PlannedPath>();
            var atEnd = new List<PlannedPath>();
            PlannedPath last = walked[to];
            Branches(walked[from].Points[0], atStart, toward: true, before);
            Branches(last.Points[Mathf.Min(last.Points.Count, last.Heights.Count) - 1], atEnd, toward: false, before);
            runs.Add(new RoadRidges.Joined.Run(from, to, atStart, atEnd));
        }
        return new RoadRidges.Joined(runs, walked);
    }

    /// <summary>Whether an end of one of <paramref name="walked"/>'s runs (RoadRidges.Runs) lies within <paramref name="within"/>
    /// of a laid road this island sees: the one cheap test before a road's junctions are read on what it stores
    /// (RoadNetworkGenerator.Ridges).</summary>
    private static volatile int s_laidCount;

    internal static bool NearALaidRoad(IReadOnlyList<PlannedPath> walked, float within)
    {
        if (s_laidCount == 0) return false;
        int me = CrossIslandReads.Me;
        lock (m_recordGate)
        {
            if (s_laid.Count == 0) return false;
            int reach = Mathf.CeilToInt(within / RoadRidges.Link);
            bool Near(Vector2 at)
            {
                var (cx, cz) = LaidCell(at);
                for (int x = cx - reach; x <= cx + reach; x++)
                    for (int z = cz - reach; z <= cz + reach; z++)
                        if (s_laidCells.TryGetValue((x, z), out var list))
                            foreach (var (road, piece, index) in list)
                                if (CrossIslandReads.Sees(me, s_laid[road].Island) && Vector2.Distance(s_laid[road].Pieces[piece][index], at) <= within) return true;
                return false;
            }
            foreach (var (from, to) in RoadRidges.Runs(walked))
            {
                PlannedPath last = walked[to];
                if (Near(walked[from].Points[0]) || Near(last.Points[Mathf.Min(last.Points.Count, last.Heights.Count) - 1])) return true;
            }
            return false;
        }
    }

    /// <summary>Endpoint-only fast check matching <see cref="NearALaidRoad"/> for a single continuous non-follow piece
    /// without allocating a <see cref="PlannedPath"/>.</summary>
    internal static bool NearALaidRoadEndpoints(Vector2 start, Vector2 end, float within)
    {
        if (s_laidCount == 0) return false;
        int me = CrossIslandReads.Me;
        lock (m_recordGate)
        {
            if (s_laid.Count == 0) return false;
            int reach = Mathf.CeilToInt(within / RoadRidges.Link);
            bool Near(Vector2 at)
            {
                var (cx, cz) = LaidCell(at);
                for (int x = cx - reach; x <= cx + reach; x++)
                    for (int z = cz - reach; z <= cz + reach; z++)
                        if (s_laidCells.TryGetValue((x, z), out var list))
                            foreach (var (road, piece, index) in list)
                                if (CrossIslandReads.Sees(me, s_laid[road].Island) && Vector2.Distance(s_laid[road].Pieces[piece][index], at) <= within) return true;
                return false;
            }
            return Near(start) || Near(end);
        }
    }

    /// <summary>
    /// The laid roads this island sees with a point within its reach of one of <paramref name="reaching"/> (each a point and how far it
    /// writes: RoadNetworkGenerator.FinishedRefusal asks with a road's written points at the writer's reach, ZoneReach / CutReach), in the
    /// laid order (<see cref="LaidBefore"/>): each its number and its pieces' points in travel order, as recorded (a ford painted on its bed
    /// or a mound an empty piece). Positions only; their ground is the caller's to read.
    /// </summary>
    internal static List<(int road, Vector2[][] pieces)> LaidNear(IReadOnlyList<(Vector2 p, float reach)> reaching)
    {
        int me = CrossIslandReads.Me;
        var found = new HashSet<int>();
        var near = new List<(int road, Vector2[][] pieces)>();
        lock (m_recordGate)
        {
            if (s_laid.Count == 0) return near;
            foreach (var (at, within) in reaching)
            {
                int reach = Mathf.CeilToInt(within / RoadRidges.Link);
                var (cx, cz) = LaidCell(at);
                for (int x = cx - reach; x <= cx + reach; x++)
                    for (int z = cz - reach; z <= cz + reach; z++)
                        if (s_laidCells.TryGetValue((x, z), out var list))
                            foreach (var (road, piece, index) in list)
                                if (!found.Contains(road) && CrossIslandReads.Sees(me, s_laid[road].Island)
                                    && Vector2.Distance(s_laid[road].Pieces[piece][index], at) <= within)
                                    found.Add(road);
            }
            var order = new List<int>(found);
            order.Sort(LaidBefore);
            foreach (int road in order) near.Add((road, s_laid[road].Pieces));
        }
        return near;
    }

    private static void Branches(Vector2 junction, List<PlannedPath> into, bool toward, int before)
    {
        int me = CrossIslandReads.Me;
        float reach = RoadRidges.JoinedReach;
        var walks = new List<List<Vector2>>();
        lock (m_recordGate)
        {
            if (s_laid.Count == 0) return;
            var nearest = new Dictionary<int, (int piece, int index, float d)>();
            var (cx, cz) = LaidCell(junction);
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    if (!s_laidCells.TryGetValue((x, z), out var list)) continue;
                    foreach (var (road, piece, index) in list)
                    {
                        if (before < s_laid.Count && LaidBefore(road, before) >= 0 || !CrossIslandReads.Sees(me, s_laid[road].Island)) continue;
                        float d = Vector2.Distance(s_laid[road].Pieces[piece][index], junction);
                        if (d > RoadRidges.Link) continue;
                        if (!nearest.TryGetValue(road, out var best) || d < best.d || d == best.d && (piece, index).CompareTo((best.piece, best.index)) < 0)
                            nearest[road] = (piece, index, d);
                    }
                }
            var met = new List<int>(nearest.Keys);
            met.Sort(LaidBefore);
            foreach (int road in met)
                foreach (int dir in new[] { 1, -1 })
                    walks.Add(Walk(s_laid[road].Pieces, nearest[road].piece, nearest[road].index, dir, reach));
        }
        foreach (List<Vector2> walk in walks)
        {
            // Its heights as stored now; it stops at the first point no longer stored as road.
            var points = new List<Vector2>(walk.Count);
            var heights = new List<float>(walk.Count);
            var one = new Vector2[1];
            foreach (Vector2 p in walk)
            {
                one[0] = p;
                if (StoredAt(one) is not RoadPoint[] stored) break;
                points.Add(p); heights.Add(stored[0].h);
            }
            if (points.Count < 2) continue;
            if (toward) { points.Reverse(); heights.Reverse(); }
            float length = 0f;
            for (int i = 1; i < points.Count; i++) length += Vector2.Distance(points[i - 1], points[i]);
            into.Add(new PlannedPath(points, heights, new List<RoadPointDebugInfo>(), RoadConstants.RoadWidth, length, false));
        }
    }

    /// <summary>A laid road's points from piece <paramref name="piece"/>'s point <paramref name="index"/> along it
    /// (<paramref name="dir"/> +1 on, -1 back) until <paramref name="reach"/> metres are passed or the road ends, on into the
    /// next piece where it joins within <see cref="RoadRidges.Link"/>.</summary>
    private static List<Vector2> Walk(Vector2[][] pieces, int piece, int index, int dir, float reach)
    {
        var points = new List<Vector2> { pieces[piece][index] };
        float along = 0f;
        int pc = piece, i = index;
        while (along < reach)
        {
            Vector2[] here = pieces[pc];
            int next = i + dir;
            if (next >= 0 && next < here.Length)
            {
                along += Vector2.Distance(here[i], here[next]);
                i = next;
                points.Add(here[i]);
                continue;
            }
            int nextPiece = pc + dir;
            if (nextPiece < 0 || nextPiece >= pieces.Length || pieces[nextPiece].Length == 0) break;
            Vector2[] there = pieces[nextPiece];
            int at = dir > 0 ? 0 : there.Length - 1;
            float gap = Vector2.Distance(here[i], there[at]);
            if (gap > RoadRidges.Link) break;
            along += gap;
            pc = nextPiece; i = at;
            if (there[at] != points[points.Count - 1]) points.Add(there[at]);
        }
        return points;
    }

    /// <summary>Forgets every laid road (<see cref="Clear"/>): the record of a network with none, which covers its length (a save's
    /// record not read: <see cref="ForgetUnreadLaid"/>).</summary>
    internal static void ClearLaid()
    {
        lock (m_recordGate) { s_laid.Clear(); s_laidCount = 0; s_laidCells.Clear(); s_laidPhase = 0; s_laidPhaseIslands = false; s_laidCoversLength = true; s_generatedIndex = null; }
    }

    /// <summary>Some laid roads' lines (their pieces' segments, a one-point piece as a point), filed by cell, for whether a point
    /// is within a distance of any of them (<see cref="ForgetOn"/>: a stored point goes with its road).</summary>
    private sealed class LaidLines
    {
        private const float Cell = 8f;
        private readonly Dictionary<(int, int), List<(Vector2 a, Vector2 b)>> m_cells = new();

        public LaidLines(IEnumerable<LaidRoad> roads)
        {
            foreach (LaidRoad road in roads)
                foreach (Vector2[] piece in road.Pieces)
                    for (int i = 0; i < piece.Length; i++)
                    {
                        Vector2 a = piece[i], b = piece[System.Math.Min(i + 1, piece.Length - 1)];
                        if (i > 0 && i == piece.Length - 1) break;
                        float minX = Mathf.Min(a.x, b.x), maxX = Mathf.Max(a.x, b.x), minZ = Mathf.Min(a.y, b.y), maxZ = Mathf.Max(a.y, b.y);
                        for (int x = CellOf(minX); x <= CellOf(maxX); x++)
                            for (int z = CellOf(minZ); z <= CellOf(maxZ); z++)
                            {
                                if (!m_cells.TryGetValue((x, z), out var list)) m_cells[(x, z)] = list = new List<(Vector2, Vector2)>();
                                list.Add((a, b));
                            }
                    }
        }

        public bool IsEmpty => m_cells.Count == 0;

        private static int CellOf(float v) => Mathf.FloorToInt(v / Cell);

        /// <summary>Whether <paramref name="p"/> is within <paramref name="distance"/> of any of the lines.</summary>
        public bool Within(Vector2 p, float distance)
        {
            if (m_cells.Count == 0) return false;
            for (int x = CellOf(p.x - distance); x <= CellOf(p.x + distance); x++)
                for (int z = CellOf(p.y - distance); z <= CellOf(p.y + distance); z++)
                {
                    if (!m_cells.TryGetValue((x, z), out var list)) continue;
                    foreach (var (a, b) in list)
                        if (Geometry2D.DistanceToSegment(p, a, b) <= distance) return true;
                }
            return false;
        }
    }

    /// <summary>One end of a laid road (<see cref="LaidEndsNear"/>): the road's number, the piece and index of its end point
    /// there, whether it is the road's start, the point, and the road's label.</summary>
    internal readonly record struct LaidEnd(int Road, int Piece, int Index, bool AtStart, Vector2 Point, string? Label);

    /// <summary>The ends of the laid roads this island worker sees (CrossIslandReads) within <paramref name="reach"/> of
    /// <paramref name="centre"/>: each road's first point of its first piece judged as road and last point of its last.</summary>
    internal static List<LaidEnd> LaidEndsNear(Vector2 centre, float reach)
    {
        var found = new List<LaidEnd>();
        int me = CrossIslandReads.Me;
        float reachSquared = reach * reach;
        lock (m_recordGate)
            for (int r = 0; r < s_laid.Count; r++)
            {
                if (!CrossIslandReads.Sees(me, s_laid[r].Island)) continue;
                if (EndAt(r, true) is LaidEnd start && (start.Point - centre).sqrMagnitude <= reachSquared) found.Add(start);
                if (EndAt(r, false) is LaidEnd end && (end.Point - centre).sqrMagnitude <= reachSquared) found.Add(end);
            }
        return found;
    }

    /// <summary>Laid road <paramref name="road"/>'s start (<paramref name="atStart"/>) or end: the first point of its first piece
    /// judged as road, or the last of its last; null where it has none. Under <see cref="m_recordGate"/>.</summary>
    private static LaidEnd? EndAt(int road, bool atStart)
    {
        LaidRoad laid = s_laid[road];
        int k = atStart ? System.Array.FindIndex(laid.Pieces, p => p.Length > 0) : System.Array.FindLastIndex(laid.Pieces, p => p.Length > 0);
        if (k < 0) return null;
        int index = atStart ? 0 : laid.Pieces[k].Length - 1;
        return new LaidEnd(road, k, index, atStart, laid.Pieces[k][index], laid.Label);
    }

    /// <summary>Laid road <paramref name="road"/>'s start (<paramref name="atStart"/>) or end, as <see cref="LaidEndsNear"/> reads a
    /// road's ends; null where it has no piece judged as road.</summary>
    internal static LaidEnd? EndOf(int road, bool atStart)
    {
        lock (m_recordGate) return EndAt(road, atStart);
    }

    /// <summary>From <paramref name="end"/> along its piece toward the road's other end, the index of the point where other
    /// network first meets the road: the junction itself, not where that network first comes near. The first stretch where
    /// another laid road's point, or a staircase's or a crossing's end (<paramref name="structureGap"/>: how far the nearest one
    /// stands from a point), comes within <paramref name="reach"/> of the road is followed on while that network keeps coming
    /// nearer, and the road's point nearest it is the junction: where a link's end lies on the road, where a road crosses it, at
    /// a structure's end. A road trimmed back to it (RoadNetworkGenerator.TrimSecondWaysIn) runs on nowhere past the join (the first point
    /// within reach can stand metres short of the link's end on the road, and that stub would be kept).
    /// Where the network met is a structure's end, the road keeps <paramref name="structureLanding"/> metres of itself off that
    /// end (RoadPitches.StructureLanding, the landing a structure's end is laid with): the point that far back toward
    /// <paramref name="end"/>, or <paramref name="end"/> itself where the piece is no longer (nothing to trim), so the structure
    /// never meets a single point of road. Null where the piece ends first: a structure
    /// stands between the end and any junction.</summary>
    internal static int? JoinAlong(LaidEnd end, float reach, System.Func<Vector2, float> structureGap, float structureLanding)
    {
        Vector2[] piece;
        lock (m_recordGate) piece = s_laid[end.Road].Pieces[end.Piece];
        int step = end.AtStart ? 1 : -1;
        // How far the nearest other network stands from the point, within reach; infinity where none is. Whether it is a
        // structure's end: in atStructure. A road nearer than the structure's end (or as near, with none) is the network met.
        bool atStructure = false;
        float Gap(Vector2 p)
        {
            float nearest = structureGap(p);
            bool found = nearest <= reach;
            atStructure = found;
            float road = NearestOtherLaid(p, reach, r => r != end.Road);
            if (found ? road < nearest * nearest : road <= reach * reach) { atStructure = false; return Mathf.Sqrt(road); }
            return found ? Mathf.Sqrt(nearest * nearest) : float.PositiveInfinity;
        }
        for (int i = end.Index; i >= 0 && i < piece.Length; i += step)
        {
            float gap = Gap(piece[i]);
            if (float.IsPositiveInfinity(gap)) continue;
            bool structure = atStructure;
            // Within reach: on to the road's point nearest the network met.
            for (int next = i + step; next >= 0 && next < piece.Length; next += step)
            {
                float nearer = Gap(piece[next]);
                if (!(nearer < gap)) break;
                (i, gap, structure) = (next, nearer, atStructure);
            }
            if (!structure) return i;
            // A structure's end: its landing of road kept off it.
            float run = 0f;
            for (int back = i - step; back != end.Index - step; back -= step)
            {
                run += Vector2.Distance(piece[back], piece[back + step]);
                if (run >= structureLanding) return back;
            }
            return end.Index;
        }
        return null;
    }

    /// <summary>
    /// The stretch of a laid road from <paramref name="end"/> back to its point <paramref name="keep"/> (kept, the junction the
    /// road now ends at) taken out of the network, every record of it with it: its stored points in every cell they are filed in,
    /// its laid record (the piece, its cells, its committed length), the points' debug record and the network's committed length.
    /// Its stored points are all its terrain work: the terrain writer levels, and the clearing clears, at the stored points alone
    /// (RoadTerrainModifier, RoadClearAreaManager). A road's stored cut-only points are its structures' (CrossingGround.CommitGround,
    /// JoinNetwork) and a stretch is trimmed only up to the first structure end (RoadNetworkGenerator.TrimSecondWaysIn), so none on
    /// the stretch is its own: they stay with their structures. The junction fill rounded onto the stretch goes with it
    /// (RoadJunctionFillet.LetGo: <paramref name="fill"/>, its stored points taken out too). Generation, on the island worker that
    /// laid it. Returns the points taken, from the old end inward; none where <paramref name="keep"/> is the end.
    /// </summary>
    internal static List<Vector2> TrimLaidEnd(LaidEnd end, int keep, out Vector2 junction, out List<Vector2> fill)
    {
        var gone = new List<Vector2>();
        fill = new List<Vector2>();
        junction = default;
        float length = 0f;
        lock (m_recordGate)
        {
            LaidRoad laid = s_laid[end.Road];
            Vector2[] piece = laid.Pieces[end.Piece];
            junction = piece[keep];
            if (end.AtStart) for (int i = 0; i < keep; i++) gone.Add(piece[i]);
            else for (int i = piece.Length - 1; i > keep; i--) gone.Add(piece[i]);
            if (gone.Count == 0) return gone;
            var kept = new Vector2[piece.Length - gone.Count];
            System.Array.Copy(piece, end.AtStart ? keep : 0, kept, 0, kept.Length);
            for (int i = 0; i < gone.Count; i++)
                length += Vector2.Distance(gone[i], i + 1 < gone.Count ? gone[i + 1] : piece[keep]);
            var pieces = (Vector2[][])laid.Pieces.Clone();
            pieces[end.Piece] = kept;
            s_laid[end.Road] = new LaidRoad(pieces, laid.Island, laid.Phase, laid.LaidBy, laid.Label, laid.Manual, Mathf.Max(0f, laid.Length - length));
            if (!laid.Manual) s_generatedIndex = null;
            Refile(end.Road, end.Piece);
            // The points' debug record, as Commit kept it.
            foreach (Vector2 p in gone) m_debugInfo.Remove(p);
        }
        fill = RoadJunctionFillet.LetGo(gone);
        var taken = new List<Vector2>(gone);
        taken.AddRange(fill);
        TakeOut(taken);
        m_roadCacheLock.EnterWriteLock();
        try { if (m_committedPathLength is float total) m_committedPathLength = Mathf.Max(0f, total - length); }
        finally { m_roadCacheLock.ExitWriteLock(); }
        return gone;
    }

    /// <summary>Stored road points taken out of the network (<see cref="TrimLaidEnd"/>, <see cref="BendJoin"/>): every record at
    /// those points this island worker sees, in every cell it is filed in, but a structure's cut-only points.</summary>
    private static void TakeOut(List<Vector2> points)
    {
        if (points.Count == 0) return;
        var taken = new HashSet<Vector2>(points);
        int me = CrossIslandReads.Me;
        RemovePoints(new CutsTakenBack(new List<Vector2>(taken), 2f * RoadConstants.RoadWidth, _ => true).Cells,
            rp => !rp.cutOnly && CrossIslandReads.Sees(me, rp.island) && taken.Contains(rp.p));
    }

    /// <summary>A laid road's piece <paramref name="piece"/> filed again in the laid cells at its points' indices (after its
    /// points changed: <see cref="TrimLaidEnd"/>, <see cref="ExtendLaidEnd"/>). Under <see cref="m_recordGate"/>.</summary>
    private static void Refile(int road, int piece)
    {
        var emptied = new List<(int, int)>();
        foreach (var cell in s_laidCells)
        {
            cell.Value.RemoveAll(e => e.road == road && e.piece == piece);
            if (cell.Value.Count == 0) emptied.Add(cell.Key);
        }
        foreach (var cell in emptied) s_laidCells.Remove(cell);
        Vector2[] points = s_laid[road].Pieces[piece];
        for (int i = 0; i < points.Length; i++)
        {
            var cell = LaidCell(points[i]);
            if (!s_laidCells.TryGetValue(cell, out var list)) s_laidCells[cell] = list = new List<(int, int, int)>();
            list.Add((road, piece, i));
        }
    }

    /// <summary>The squared distance from <paramref name="p"/> to the nearest point of a laid road this island worker sees
    /// (CrossIslandReads) for which <paramref name="counts"/> holds, among those within <paramref name="reach"/> of it; infinity where
    /// none is. The one "other network near this point" read of the laid record (<see cref="JoinAlong"/>, <see cref="BendJoin"/>).</summary>
    private static float NearestOtherLaid(Vector2 p, float reach, System.Func<int, bool> counts)
    {
        int rings = Mathf.CeilToInt(reach / RoadRidges.Link);
        int me = CrossIslandReads.Me;
        float reachSquared = reach * reach, nearest = float.PositiveInfinity;
        var (cx, cz) = LaidCell(p);
        lock (m_recordGate)
            for (int dx = -rings; dx <= rings; dx++)
                for (int dz = -rings; dz <= rings; dz++)
                {
                    if (!s_laidCells.TryGetValue((cx + dx, cz + dz), out var near)) continue;
                    foreach (var (road, k, index) in near)
                    {
                        if (!counts(road) || !CrossIslandReads.Sees(me, s_laid[road].Island)) continue;
                        float d = (s_laid[road].Pieces[k][index] - p).sqrMagnitude;
                        if (d <= reachSquared && d < nearest) nearest = d;
                    }
                }
        return nearest;
    }

    /// <summary><paramref name="end"/> as the laid record now holds it: the same end, at its piece's current index, where its piece
    /// still ends at <paramref name="end"/>'s point; null where it no longer does (a trim or a bend took that end since it was
    /// read, or the piece lost points at its other end and the index moved: read again).</summary>
    internal static LaidEnd? StillEnds(LaidEnd end)
    {
        lock (m_recordGate)
        {
            Vector2[] piece = s_laid[end.Road].Pieces[end.Piece];
            if (piece.Length == 0) return null;
            int index = end.AtStart ? 0 : piece.Length - 1;
            return piece[index] == end.Point ? end with { Index = index } : null;
        }
    }

    /// <summary>A laid road's end (<paramref name="end"/>, as the record holds it now) carried on along <paramref name="through"/>,
    /// points already stored (a bend's arc, <see cref="BendJoin"/>), in order from that end outward: the laid record then reads one
    /// road running on through them, its committed length and the network's with them. Returns the road's new end point.</summary>
    private static Vector2 ExtendLaidEnd(LaidEnd end, IReadOnlyList<Vector2> through)
    {
        float length = 0f;
        Vector2 last = end.Point;
        foreach (Vector2 q in through) { length += Vector2.Distance(last, q); last = q; }
        lock (m_recordGate)
        {
            LaidRoad laid = s_laid[end.Road];
            Vector2[] piece = laid.Pieces[end.Piece];
            var longer = new List<Vector2>(piece.Length + through.Count);
            if (end.AtStart)
            {
                for (int i = through.Count - 1; i >= 0; i--) longer.Add(through[i]);
                longer.AddRange(piece);
            }
            else
            {
                longer.AddRange(piece);
                longer.AddRange(through);
            }
            var pieces = (Vector2[][])laid.Pieces.Clone();
            pieces[end.Piece] = longer.ToArray();
            s_laid[end.Road] = new LaidRoad(pieces, laid.Island, laid.Phase, laid.LaidBy, laid.Label, laid.Manual, laid.Length + length);
            if (!laid.Manual) s_generatedIndex = null;
            Refile(end.Road, end.Piece);
        }
        m_roadCacheLock.EnterWriteLock();
        try { if (m_committedPathLength is float total) m_committedPathLength = total + length; }
        finally { m_roadCacheLock.ExitWriteLock(); }
        return last;
    }

    /// <summary>One road's stretch trimmed to lay a bend (<see cref="BendJoin"/>): the road's end as it stood, the point it now
    /// ends at, and the points taken.</summary>
    internal readonly record struct BentEnd(LaidEnd End, Vector2 Now, List<Vector2> Gone);

    /// <summary>A join laid as one road's bend (<see cref="BendJoin"/>): the two roads' stretches taken (the met road's first, its
    /// Now the end it has once carried on round the bend), the junction fill's points let go, the road laid between the two
    /// roads' kept points (<see cref="Line"/> at <see cref="Heights"/>; empty on the fill's arc, whose points were stored with the
    /// fill), the road's width there, the radius its turn at the join is rounded on (Shape's; the fill's on its arc), and
    /// whether it is laid on the junction fill's arc.</summary>
    internal sealed record LaidBend(List<BentEnd> Ends, List<Vector2> Fill, List<Vector2> Line, List<float> Heights, float Width,
        float Radius, bool OnFillArc);

    /// <summary>
    /// Where two roads meet end to end at <paramref name="junction"/> (the end of <paramref name="metRoad"/>, and one other road's
    /// end within RoadRide.Reach of it, nothing else), the two are laid as one road bending there, so it looks like a single road,
    /// not two roads running into each other. Asked where a trim leaves a road ending at a junction
    /// (RoadNetworkGenerator.TrimSecondWaysIn) and where a road is first laid with an end on another road's end
    /// (RoadNetworkGenerator.BendJoinsAtEnds). The one verdict on whether a join is laid so, and its laying:
    /// <list type="bullet">
    /// <item>The roads: both laid by this island worker (or anywhere off one), neither asked for by a player, and neither end a
    /// Location's way in (LocationWaysIn.EndsNear) nor the start of a walk on to one (WalkOn.FromNear).</item>
    /// <item>The road's own bend first: the bend owner (RoadSwitchbacks.JoinBend, RoadSwitchbacks.Shape) shapes the line from the
    /// met road's leg through the corner the two legs make to the other road's, each leg as far as that road runs within half its
    /// width of the line from its end (<see cref="StraightFrom"/>), the corner where the legs' lines meet, within RoadRide.Reach
    /// of the junction: the turn there rounded as any bend of a road between those legs is. Each road is trimmed back to its
    /// first point, walking in from its end, as far from the corner as the curve's end on its side, and the curve is laid between the two kept points, its heights read along it from one kept point's to the other's.
    /// Laid only where the curve stands clear (RoadJunctionFillet.Clear: no Location, water, or earthwork past the fill's; no
    /// staircase's flight, RoadStairRuns.OnALaidFlight) and meets itself and both roads as two pieces of road meet
    /// (RoadNetworkGenerator.PiecesMeet).</item>
    /// <item>Else the junction fill's arc, where exactly one fill is kept at the junction (RoadJunctionFillet.FillsAt) serving the
    /// other road's end, keeping exactly one corner whose arc has two ends: the arc tangent to both centrelines at the junction's
    /// radius (RoadSwitchbacks.JunctionRadius, the least bend). Each road is trimmed back to where the arc leaves its line; the arc
    /// kept as the bend's line, the rest of the fill let go (RoadJunctionFillet.LayBend). Where no fill is kept there, Shape's least
    /// bend instead (RoadSwitchbacks.LeastBends), laid as its own bend is.</item>
    /// <item>Either way, refused where a road's piece ends first, or where any point a road would lose or the bend would lay has a
    /// structure's end (<paramref name="structureGap"/>, as <see cref="JoinAlong"/> reads it) or a point of any third road
    /// (<see cref="NearestOtherLaid"/>, the read JoinAlong makes) within RoadRide.Reach: nothing else may meet either road where
    /// the bend runs.</item>
    /// <item>Laid: both stretches trimmed with every record (<see cref="TrimLaidEnd"/>: the fills rounded onto them with them), the
    /// bend's own line stored levelled and painted (<see cref="CommitLevelled"/>), and the met road's laid piece carried on through
    /// the bend (<see cref="ExtendLaidEnd"/>), so the laid record (later stitches, saves and reloads) reads one road running round
    /// the bend to the other road's end, not two dead ends.</item>
    /// </list>
    /// Otherwise the join is left as it is. Returns the bend laid, or null where none was.
    /// </summary>
    internal static LaidBend? BendJoin(Vector2 junction, int metRoad, System.Func<Vector2, float> structureGap, WorldGenerator? world,
        RoadRules rules, out string? why)
    {
        why = null;
        string? said = null;
        LaidBend? No(string reason) { said = reason; return null; }
        int? NoKeep(string reason) { said = reason; return null; }
        float reach = RoadRide.Reach;
        List<LaidEnd> ends = LaidEndsNear(junction, reach);
        int met = ends.FindIndex(e => e.Road == metRoad && e.Point == junction);
        List<LaidEnd> others = ends.FindAll(e => e.Road != metRoad);
        if (met < 0 || others.Count != 1) { why = "not two road ends alone at the join"; return null; }
        LaidEnd metEnd = ends[met], ownEnd = others[0];
        int me = CrossIslandReads.Me;
        Vector2[] metPiece, ownPiece;
        lock (m_recordGate)
        {
            foreach (int road in new[] { metEnd.Road, ownEnd.Road })
                if (s_laid[road].Manual || (me != 0 && s_laid[road].Island != me)) { why = "a manual road, or another island's"; return null; }
            metPiece = s_laid[metEnd.Road].Pieces[metEnd.Piece];
            ownPiece = s_laid[ownEnd.Road].Pieces[ownEnd.Piece];
        }
        foreach (LaidEnd end in new[] { metEnd, ownEnd })
            if (LocationWaysIn.EndsNear(end.Point, reach) || WalkOn.FromNear(end.Point, reach)) { why = "an end is a Location's way in"; return null; }
        bool Third(int road) => road != metEnd.Road && road != ownEnd.Road;
        // Nothing else meets the roads here: no structure's end, no third road within reach.
        bool Alone(Vector2 p) => structureGap(p) > reach && float.IsPositiveInfinity(NearestOtherLaid(p, reach, Third));
        // The point each road is trimmed back to: its first, walking in from its end, at least <paramref name="from"/> from
        // <paramref name="corner"/> (along <paramref name="along"/> where given, else straight; within the bend owner's nearness of
        // two points, RoadSwitchbacks.SamePoint, counts); null where the piece ends first, where the end itself is that far
        // (nothing to take), or where a point it would take is not alone.
        int? KeepPast(LaidEnd end, Vector2[] piece, Vector2 corner, float from, Vector2? along)
        {
            int step = end.AtStart ? 1 : -1;
            for (int i = end.Index; i >= 0 && i < piece.Length; i += step)
            {
                float d = along is Vector2 a ? Vector2.Dot(piece[i] - corner, a) : Vector2.Distance(piece[i], corner);
                if (d >= from - RoadSwitchbacks.SamePoint) return i == end.Index ? NoKeep("a road's end already stands past the curve's end") : i;
                if (!Alone(piece[i])) return NoKeep(System.FormattableString.Invariant($"a structure's end or a third road beside ({piece[i].x:F1}, {piece[i].y:F1})"));
            }
            return NoKeep("a road's piece ends first");
        }
        if (StoredAt(new[] { junction }) is not RoadPoint[] at) { why = "the join is not stored"; return null; }
        float width = at[0].w;

        // The road's own bend (Shape's) between the two roads' legs, with full arcs, or on the least radius.
        LaidBend? OwnBend(bool least)
        {
            if (StraightFrom(metEnd, metPiece, width * 0.5f) is not int legMet
                || StraightFrom(ownEnd, ownPiece, width * 0.5f) is not int legOwn) return No("no straight leg");
            // The corner the two legs make: where their lines meet, each from its far point through its road's end (the other
            // road's end can stand off the met road's, as a fill carries it, or a road's end laid beside another's), near the join.
            Vector2 intoMet = metEnd.Point - metPiece[legMet], intoOwn = ownEnd.Point - ownPiece[legOwn];
            float across = Geometry2D.Cross(intoMet, intoOwn);
            Vector2 corner = junction;
            if (FloatBits.Abs(across) > 0f)
            {
                corner = metEnd.Point + intoMet * (Geometry2D.Cross(ownEnd.Point - metEnd.Point, intoOwn) / across);
                if (Vector2.Distance(corner, junction) > reach) return No("its legs meet far off the join");
            }
            var line = new List<Vector2> { metPiece[legMet], corner, ownPiece[legOwn] };
            if (StoredAt(new[] { line[0], line[2] }) is not RoadPoint[] legs) return No("a leg's end is not stored");
            float HeightOf(Vector2 q) => q == line[0] ? legs[0].h : q == line[2] ? legs[1].h : at[0].h;
            if (RoadSwitchbacks.JoinBend(line, width, rules, HeightOf, least, out List<bool>? curve, out EndTurn turn) is not List<Vector2> shaped
                || curve == null) return No("the bend owner lays no bend there");
            int first = curve.IndexOf(true), last = curve.LastIndexOf(true);
            if (first < 0 || last <= first) return No("the bend owner lays no curve there");
            if (KeepPast(metEnd, metPiece, corner, Vector2.Distance(shaped[first], corner), null) is not int keepMet
                || KeepPast(ownEnd, ownPiece, corner, Vector2.Distance(shaped[last], corner), null) is not int keepOwn) return null;
            if (StoredAt(new[] { metPiece[keepMet], ownPiece[keepOwn] }) is not RoadPoint[] kept) return No("a kept point is not stored");
            // The bend from the met road's kept point to the other's, its heights read along it from one to the other. A curve's
            // end on a kept point is that point.
            List<Vector2> bend = shaped.GetRange(first, last - first + 1);
            if (Vector2.Distance(bend[0], metPiece[keepMet]) < RoadSwitchbacks.SamePoint) bend.RemoveAt(0);
            if (bend.Count > 0 && Vector2.Distance(bend[bend.Count - 1], ownPiece[keepOwn]) < RoadSwitchbacks.SamePoint) bend.RemoveAt(bend.Count - 1);
            if (bend.Count == 0) return No("the bend owner lays no curve there");
            var run = new List<Vector2>(bend.Count + 2) { metPiece[keepMet] };
            run.AddRange(bend);
            run.Add(ownPiece[keepOwn]);
            var along = new float[run.Count];
            for (int i = 1; i < run.Count; i++) along[i] = along[i - 1] + Vector2.Distance(run[i - 1], run[i]);
            var heights = new List<float>(run.Count);
            for (int i = 0; i < run.Count; i++) heights.Add(Mathf.Lerp(kept[0].h, kept[1].h, along[run.Count - 1] > 0f ? along[i] / along[run.Count - 1] : 0f));
            for (int i = 1; i < run.Count; i++)
                if (!RoadNetworkGenerator.PiecesMeet(FloatBits.Abs(heights[i] - heights[i - 1]), Vector2.Distance(run[i - 1], run[i]))) return No("over the grade cap");
            List<float> bendHeights = heights.GetRange(1, bend.Count);
            if (!bend.TrueForAll(Alone)) return No("a structure's end or a third road beside the curve");
            if (!RoadJunctionFillet.Clear(bend, bendHeights, width, world, rules)) return No("in a Location, in water or past the earthwork");
            if (RoadStairRuns.OnALaidFlight(bend, bendHeights, out _, world, rules)) return No("on a staircase's flight");
            var bent = new List<BentEnd>();
            var fill = new List<Vector2>();
            foreach (var (end, keep) in new[] { (metEnd, keepMet), (ownEnd, keepOwn) })
            {
                List<Vector2> gone = TrimLaidEnd(end, keep, out Vector2 now, out List<Vector2> more);
                fill.AddRange(more);
                bent.Add(new BentEnd(end, now, gone));
            }
            CommitLevelled(bend, bendHeights, width);
            if (StillEnds(metEnd with { Point = bent[0].Now }) is LaidEnd metNow)
                bent[0] = bent[0] with { Now = ExtendLaidEnd(metNow, bend) };
            return new LaidBend(bent, fill, bend, bendHeights, width, turn.Radius, false);
        }

        // The junction fill's arc.
        LaidBend? OnFillArc()
        {
            List<RoadJunctionFillet.AtJunction> fills = RoadJunctionFillet.FillsAt(junction);
            if (fills.Count != 1 || fills[0].End != ownEnd.Point || fills[0].Corners != 1 || fills[0].Arc.Count < 2) return No("no one corner of fill to bend on");
            RoadJunctionFillet.AtJunction fillAt = fills[0];
            IReadOnlyList<Vector2> arc = fillAt.Arc;
            // The arc runs from the served road's line (its first point) to the met road's (its last). Each road is trimmed back
            // to its first point as far from the junction along the line to the arc's end there as that end is.
            Vector2 onOwn = arc[0], onOther = arc[arc.Count - 1];
            float runMet = Vector2.Distance(onOther, junction), runOwn = Vector2.Distance(onOwn, junction);
            if (!(runMet > 0f) || !(runOwn > 0f)) return No("the fill's arc starts at the join");
            foreach (Vector2 q in arc) if (!Alone(q)) return No("a structure's end or a third road beside the fill's arc");
            if (KeepPast(metEnd, metPiece, junction, runMet, (onOther - junction) * (1f / runMet)) is not int keepMet
                || KeepPast(ownEnd, ownPiece, junction, runOwn, (onOwn - junction) * (1f / runOwn)) is not int keepOwn) return null;
            if (RoadJunctionFillet.LayBend(fillAt, metEnd.Label) is not List<Vector2> letGo) return No("the fill changed");
            var fill = new List<Vector2>(letGo);
            TakeOut(fill);
            var bent = new List<BentEnd>();
            foreach (var (end, keep) in new[] { (metEnd, keepMet), (ownEnd, keepOwn) })
            {
                List<Vector2> gone = TrimLaidEnd(end, keep, out Vector2 now, out List<Vector2> more);
                fill.AddRange(more);
                bent.Add(new BentEnd(end, now, gone));
            }
            // The met road carried on round the arc, from its end at the arc's last point to its first.
            if (StillEnds(metEnd with { Point = bent[0].Now }) is LaidEnd metNow)
            {
                var round = new List<Vector2>(arc.Count);
                for (int i = arc.Count - 1; i >= 0; i--) round.Add(arc[i]);
                bent[0] = bent[0] with { Now = ExtendLaidEnd(metNow, round) };
            }
            float radius = RoadSwitchbacks.JunctionRadius(rules) + fillAt.Fill.Width * 0.5f;
            return new LaidBend(bent, fill, new List<Vector2>(), new List<float>(), fillAt.Fill.Width, radius, true);
        }

        if (OwnBend(least: false) is LaidBend own) return own;
        string ownWhy = $"its own bend: {said}";
        bool filled = RoadJunctionFillet.FillsAt(junction).Count > 0;
        LaidBend? next = filled ? OnFillArc() : OwnBend(least: true);
        why = next == null ? $"{ownWhy}; {(filled ? "the fill's arc" : "its least bend")}: {said}" : ownWhy;
        return next;
    }

    /// <summary>How far a laid road runs straight from its end <paramref name="end"/>: the index of its farthest point, walking in
    /// from that end, such that every point from the end to it lies within <paramref name="half"/> of the line from the end to it
    /// (a bend's leg, <see cref="BendJoin"/>); null where not even its next point does.</summary>
    private static int? StraightFrom(LaidEnd end, Vector2[] piece, float half)
    {
        Vector2 from = piece[end.Index];
        int step = end.AtStart ? 1 : -1;
        int? farthest = null;
        for (int i = end.Index + step; i >= 0 && i < piece.Length; i += step)
        {
            Vector2 to = piece[i];
            for (int k = end.Index; k != i; k += step)
                if (Geometry2D.DistanceToSegment(piece[k], from, to) > half) return farthest;
            farthest = i;
        }
        return farthest;
    }
}
