using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What a zone's ground and paint were before each road that can be torn up was written there, and as that write left them,
/// for every vertex it changed and no other: saved on the zone's terrain compiler beside the game's own terrain, so whoever owns the
/// zone writes it and reads it, and a zone no such road was written in holds none. A road torn up (RoadTerrainModifier.TakeOut) is
/// put back from it, a player's earlier digging included; and ground the game no longer shows as the last write left it is a player's
/// work since (<see cref="Untouched"/>), whatever neighbouring roads were written there after it, each with an entry of its own.
/// The one owner of a road's change to the ground (docs/OWNERS.md).
/// </summary>
internal sealed class WrittenGround
{
    /// <summary>ZDO key on a zone's terrain compiler.</summary>
    private static readonly int Key = "ProceduralRoads_GroundBefore".GetStableHashCode();
    private const int Format = 2;

    /// <summary>One vertex of the game's terrain compiler, its height change and its paint as the game saves them: nothing where unmodified.</summary>
    internal readonly struct Vertex
    {
        internal readonly bool Modified, Painted;
        internal readonly float Level, Smooth;
        internal readonly Color Paint;
        internal Vertex(bool modified, float level, float smooth, bool painted, Color paint)
        {
            Modified = modified; Painted = painted;
            (Level, Smooth) = modified ? (level, smooth) : (0f, 0f);
            Paint = painted ? paint : default;
        }

        /// <summary>Whether the game shows the same ground for both. Its operations mark every vertex in their reach, and level the
        /// smoothing in, also where they change nothing: neither is a change.</summary>
        internal bool SameHeight(in Vertex o) => Shown == o.Shown;

        /// <summary>Whether the game shows the same paint for both: an unmarked vertex shows no dirt, cultivation or paving, as a marked one whose
        /// three channels are 0. The fourth is the generator's (how much grows there); the game's tools keep it, and an unmarked vertex
        /// does not tell it, so it counts only between two marked ones.</summary>
        internal bool SamePaint(in Vertex o) => SameChannel(Paint.r, o.Paint.r) && SameChannel(Paint.g, o.Paint.g) && SameChannel(Paint.b, o.Paint.b)
            && (!Painted || !o.Painted || SameChannel(Paint.a, o.Paint.a));

        /// <summary>Whether the game saves the same height change for both, marks included: how a road's own write is told from none (Remember).</summary>
        internal bool HeightSavedAs(in Vertex o) => Modified == o.Modified && Level == o.Level && Smooth == o.Smooth;
        /// <summary>Whether the game saves the same paint for both, marks included.</summary>
        internal bool PaintSavedAs(in Vertex o) =>
            Painted == o.Painted && Paint.r == o.Paint.r && Paint.g == o.Paint.g && Paint.b == o.Paint.b && Paint.a == o.Paint.a;

        /// <summary>The change to the ground the game applies (TerrainComp.ApplyToHeightmap).</summary>
        internal float Shown => Mathf.Clamp(Level + Smooth, RoadConstants.TerrainDeltaMin, RoadConstants.TerrainDeltaMax);

        /// <summary>The game reads the paint it paints over from a texture of 8 bits a channel, so paint it leaves as it was comes back rounded: the
        /// same within half a step of that texture.</summary>
        private static bool SameChannel(float a, float b) => FloatBits.Abs(a - b) <= 0.501f / 255f;
    }

    /// <summary>One write at one vertex: between the network's versions <see cref="From"/> (0 for ground no road had been written on) and <see cref="To"/>.</summary>
    internal readonly struct Entry
    {
        internal readonly int From, To;
        /// <summary>The network's additions it was written for that changed this vertex, first to last: one that only reaches it is not
        /// among them (RoadTerrainModifier.Shares). One array for every vertex they share.</summary>
        internal readonly int[] Roads;
        internal readonly Vertex Before, After;
        internal Entry(int from, int to, int[] roads, in Vertex before, in Vertex after) { From = from; To = to; Roads = roads; Before = before; After = after; }
        /// <summary>It wrote the network's additions past this one, up to <see cref="Last"/>.</summary>
        internal int Past => From == 0 ? -1 : RoadSpatialGrid.AppendsCarriedBy(From);
        internal int Last => RoadSpatialGrid.AppendsCarriedBy(To);
        internal bool ChangedBy(int addition) => Array.IndexOf(Roads, addition) >= 0;
        internal bool ChangedByOneAfter(int addition) => Newest > addition;
        /// <summary>The last of <see cref="Roads"/>.</summary>
        internal int Newest => Roads[Roads.Length - 1];
        /// <summary>Whether it wrote one addition alone: the ground before it is the ground without it.</summary>
        internal bool Alone => Last - Past == 1;
    }

    /// <summary>By vertex, its writes in the order they were made.</summary>
    internal readonly Dictionary<int, List<Entry>> At = new();

    internal void Add(int vertex, in Entry entry)
    {
        if (!At.TryGetValue(vertex, out List<Entry>? writes)) At[vertex] = writes = new List<Entry>(1);
        writes.Add(entry);
    }

    /// <summary>Whether the ground (<paramref name="height"/>) or the paint at a vertex is still as the writes from
    /// <paramref name="first"/> on left it: nobody changed it between two of them or since the last.</summary>
    internal static bool Untouched(List<Entry> writes, int first, in Vertex now, bool height)
    {
        for (int i = first; i < writes.Count; i++)
        {
            Vertex next = i + 1 < writes.Count ? writes[i + 1].Before : now, left = writes[i].After;
            if (height ? !left.SameHeight(next) : !left.SamePaint(next)) return false;
        }
        return true;
    }

    /// <summary>What was dug (below 0) or raised at a vertex since the write <paramref name="first"/>, between its writes and since the last.</summary>
    internal static (float level, float smooth) Work(List<Entry> writes, int first, in Vertex now)
    {
        float level = 0f, smooth = 0f;
        for (int i = first; i < writes.Count; i++)
        {
            Vertex next = i + 1 < writes.Count ? writes[i + 1].Before : now, left = writes[i].After;
            level += next.Level - left.Level;
            smooth += next.Smooth - left.Smooth;
        }
        return (level, smooth);
    }

    /// <summary>The compiler's vertices as they are.</summary>
    internal static Vertex[] Now(TerrainComp compiler)
    {
        var now = new Vertex[compiler.m_levelDelta.Length];
        for (int i = 0; i < now.Length; i++)
            now[i] = new Vertex(compiler.m_modifiedHeight[i], compiler.m_levelDelta[i], compiler.m_smoothDelta[i],
                i < compiler.m_modifiedPaint.Length && compiler.m_modifiedPaint[i], i < compiler.m_paintMask.Length ? compiler.m_paintMask[i] : default);
        return now;
    }

    /// <summary>The game's saved terrain (TerrainComp.Save, see <see cref="TerrainFingerprint"/>), read as its Load reads it; null
    /// where there is none or it does not read. Paint saved on an older grid is left unread (heights only).</summary>
    internal static Vertex[]? Saved(ZDO compiler)
    {
        byte[]? data = compiler.GetByteArray(ZDOVars.s_TCData);
        if (data == null || data.Length == 0) return null;
        try
        {
            var package = new ZPackage(Utils.Decompress(data));
            package.ReadInt();
            package.ReadInt();
            package.ReadVector3();
            package.ReadSingle();
            int count = package.ReadInt(), side = Mathf.RoundToInt(Mathf.Sqrt(count));
            if (side <= 1 || side * side != count) return null;
            var heights = new (bool modified, float level, float smooth)[count];
            for (int i = 0; i < count; i++)
                if (package.ReadBool()) heights[i] = (true, package.ReadSingle(), package.ReadSingle());
            bool paint = package.ReadInt() == count;
            var saved = new Vertex[count];
            for (int i = 0; i < count; i++)
            {
                bool painted = paint && package.ReadBool();
                saved[i] = new Vertex(heights[i].modified, heights[i].level, heights[i].smooth, painted,
                    painted ? new Color(package.ReadSingle(), package.ReadSingle(), package.ReadSingle(), package.ReadSingle()) : default);
            }
            return saved;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>How much a zone's <paramref name="saved"/> terrain raises (below 0 lowers) the ground <paramref name="off"/> the zone's middle, between its vertices a metre apart.</summary>
    internal static float ChangeAt(Vertex[] saved, Vector3 off)
    {
        int side = Mathf.RoundToInt(Mathf.Sqrt(saved.Length)), last = side - 1;
        float x = Mathf.Clamp(off.x + last * 0.5f, 0f, last), z = Mathf.Clamp(off.z + last * 0.5f, 0f, last);
        int x0 = Math.Min((int)x, last - 1), z0 = Math.Min((int)z, last - 1);
        float Row(int row) => Mathf.Lerp(saved[row * side + x0].Shown, saved[row * side + x0 + 1].Shown, x - x0);
        return Mathf.Lerp(Row(z0), Row(z0 + 1), z - z0);
    }

    /// <summary>Whether a zone's saved terrain shows its ground and paint as the world made them, whatever is marked in it. One that does not read shows something.</summary>
    internal static bool ShowsNothing(ZDO compiler)
    {
        if (compiler.GetByteArray(ZDOVars.s_TCData) is not { Length: > 0 } data) return true;
        return (bool)s_showsNothing.GetValue(data, _ =>
        {
#if ROADS_TESTS
            UnpackedForTests++;
#endif
            return Saved(compiler) is Vertex[] saved && Array.TrueForAll(saved, v => v.SameHeight(default) && v.SamePaint(default));
        });
    }

    /// <summary>What <see cref="ShowsNothing"/> found in each saved terrain, as long as it is held: the game saves a zone's anew, never into the same array.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], object> s_showsNothing = new();
#if ROADS_TESTS
    internal static int UnpackedForTests;
#endif

    /// <summary>A zone's, off its compiler; null where it holds none. One that cannot be read, or an entry of another network, is
    /// as none: that ground stays as it is.</summary>
    internal static WrittenGround? Read(ZDO compiler)
    {
        byte[]? data = compiler.GetByteArray(Key);
        if (data == null || data.Length == 0) return null;
        var ground = new WrittenGround();
        try
        {
            using var r = new BinaryReader(new MemoryStream(Utils.Decompress(data)));
            int format = r.ReadInt32();
            if (format != 1 && format != Format) return null;
            for (int groups = r.ReadInt32(); groups > 0; groups--)
            {
                int from = r.ReadInt32(), to = r.ReadInt32();
                int roadCount = format == 1 ? r.ReadByte() : r.ReadUInt16();
                var roads = new int[roadCount];
                if (roads.Length == 0) throw new InvalidDataException("a write for no road");
                for (int i = 0; i < roads.Length; i++) roads[i] = r.ReadInt32();
                int count = r.ReadInt32();
                bool known = RoadSpatialGrid.AppendsCarriedBy(to) >= 0;
                for (; count > 0; count--)
                {
                    int vertex = r.ReadUInt16();
                    byte flags = r.ReadByte();
                    Vertex before = ReadVertex(r, flags), after = ReadVertex(r, flags >> 2);
                    if (known) ground.Add(vertex, new Entry(from, to, roads, before, after));
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"The ground from before the roads in zone {ZoneSystem.GetZone(compiler.GetPosition())} could not be read ({e.Message}); it stays as it is if they are torn up.");
            return null;
        }
        foreach (List<Entry> writes in ground.At.Values)
            writes.Sort((a, b) => a.Newest != b.Newest ? a.Newest.CompareTo(b.Newest) : a.Last.CompareTo(b.Last));
        return ground.At.Count > 0 ? ground : null;
    }

    internal void Save(ZDO compiler)
    {
        var groups = new List<List<(int vertex, Entry entry)>>();
        foreach (var at in At)
            foreach (Entry e in at.Value)
            {
                var group = groups.Find(g => g[0].entry.From == e.From && g[0].entry.To == e.To && Same(g[0].entry.Roads, e.Roads));
                if (group == null) groups.Add(group = new());
                group.Add((at.Key, e));
            }
        if (groups.Count == 0)
        {
            if (compiler.GetByteArray(Key) is { Length: > 0 }) compiler.Set(Key, Array.Empty<byte>());
            return;
        }
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(Format);
            w.Write(groups.Count);
            foreach (var group in groups)
            {
                Entry of = group[0].entry;
                if (of.Roads.Length > ushort.MaxValue) throw new InvalidOperationException("Too many road additions in a single WrittenGround entry.");
                w.Write(of.From); w.Write(of.To);
                w.Write((ushort)of.Roads.Length);
                foreach (int road in of.Roads) w.Write(road);
                w.Write(group.Count);
                foreach (var (vertex, e) in group)
                {
                    w.Write((ushort)vertex);
                    w.Write((byte)(Flags(e.Before) | Flags(e.After) << 2));
                    WriteVertex(w, e.Before);
                    WriteVertex(w, e.After);
                }
            }
        }
        compiler.Set(Key, Utils.Compress(ms.ToArray()));
    }

    /// <summary>Whether two writes were for the same additions.</summary>
    internal static bool Same(int[] a, int[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    internal static int Flags(in Vertex v) => (v.Modified ? 1 : 0) | (v.Painted ? 2 : 0);

    internal static void WriteVertex(BinaryWriter w, in Vertex v)
    {
        if (v.Modified) { w.Write(v.Level); w.Write(v.Smooth); }
        if (v.Painted) { w.Write(v.Paint.r); w.Write(v.Paint.g); w.Write(v.Paint.b); w.Write(v.Paint.a); }
    }

    internal static Vertex ReadVertex(BinaryReader r, int flags)
    {
        bool modified = (flags & 1) != 0, painted = (flags & 2) != 0;
        float level = modified ? r.ReadSingle() : 0f, smooth = modified ? r.ReadSingle() : 0f;
        return new Vertex(modified, level, smooth, painted, painted ? new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) : default);
    }
}
