using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The parts every checkpoint of a staged island is written and read with (RoadNetworkGenerator.IslandRoute, its routing;
/// <see cref="IslandImage"/>, its share of the stores): exact float bits, sets and maps in one sorted order (one state writes one
/// byte string), and every count read back bounded by the bytes left (<see cref="Count"/>), so a cut or foreign record is
/// refused rather than read as something else.
/// </summary>
internal static class CheckpointCodec
{
    internal static int Bits(float f) => FloatBits.ToInt(f);

    internal static int CompareVector2(Vector2 a, Vector2 b)
    {
        int c = Bits(a.x).CompareTo(Bits(b.x));
        return c != 0 ? c : Bits(a.y).CompareTo(Bits(b.y));
    }

    internal static int CompareVector3(Vector3 a, Vector3 b)
    {
        int c = Bits(a.x).CompareTo(Bits(b.x)); if (c != 0) return c;
        c = Bits(a.y).CompareTo(Bits(b.y)); if (c != 0) return c;
        return Bits(a.z).CompareTo(Bits(b.z));
    }

    internal static int ComparePair((Vector3, Vector3) a, (Vector3, Vector3) b)
    {
        int c = CompareVector3(a.Item1, b.Item1);
        return c != 0 ? c : CompareVector3(a.Item2, b.Item2);
    }

    internal static int CompareKey((float, float) a, (float, float) b)
    {
        int c = Bits(a.Item1).CompareTo(Bits(b.Item1));
        return c != 0 ? c : Bits(a.Item2).CompareTo(Bits(b.Item2));
    }

    /// <summary>A count read back, refused when negative or longer than the bytes left could hold (<paramref name="each"/>
    /// bytes at least per entry).</summary>
    internal static int Count(BinaryReader r, int each)
    {
        int n = r.ReadInt32();
        long left = r.BaseStream.Length - r.BaseStream.Position;
        if (n < 0 || (long)n * each > left) throw new InvalidDataException($"checkpoint count {n} past its bytes ({left} left)");
        return n;
    }

    internal static void WriteVector2(BinaryWriter w, Vector2 v) { w.Write(v.x); w.Write(v.y); }
    internal static Vector2 ReadVector2(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle());
    internal static void WriteVector3(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    internal static Vector3 ReadVector3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    internal static void WriteInts(BinaryWriter w, IReadOnlyList<int> list) { w.Write(list.Count); foreach (int i in list) w.Write(i); }
    internal static List<int> ReadInts(BinaryReader r) { int n = Count(r, 4); var list = new List<int>(n); for (int i = 0; i < n; i++) list.Add(r.ReadInt32()); return list; }

    internal static void WriteKeys(BinaryWriter w, IEnumerable<(float, float)> keys)
    {
        var list = keys.ToList();
        list.Sort(CompareKey);
        w.Write(list.Count); foreach (var k in list) { w.Write(k.Item1); w.Write(k.Item2); }
    }

    internal static HashSet<(float, float)> ReadKeys(BinaryReader r)
    { int n = Count(r, 8); var set = new HashSet<(float, float)>(); for (int i = 0; i < n; i++) set.Add((r.ReadSingle(), r.ReadSingle())); return set; }

    internal static void WriteDestinations(BinaryWriter w, IReadOnlyList<(string name, Vector3 position, float radius)> list)
    { w.Write(list.Count); foreach (var d in list) { w.Write(d.name); WriteVector3(w, d.position); w.Write(d.radius); } }

    internal static List<(string name, Vector3 position, float radius)> ReadDestinations(BinaryReader r)
    { int n = Count(r, 17); var list = new List<(string, Vector3, float)>(n); for (int i = 0; i < n; i++) list.Add((r.ReadString(), ReadVector3(r), r.ReadSingle())); return list; }

    internal static void WriteLocations(BinaryWriter w, IReadOnlyList<RoadConnectionPlanner.Location> list)
    { w.Write(list.Count); foreach (var l in list) { w.Write(l.Name); WriteVector3(w, l.Position); w.Write(l.Radius); } }

    internal static List<RoadConnectionPlanner.Location> ReadLocations(BinaryReader r)
    { int n = Count(r, 17); var list = new List<RoadConnectionPlanner.Location>(n); for (int i = 0; i < n; i++) list.Add(new(r.ReadString(), ReadVector3(r), r.ReadSingle())); return list; }

    /// <summary>A string or none.</summary>
    internal static void WriteOptional(BinaryWriter w, string? s) { w.Write(s != null); if (s != null) w.Write(s); }
    internal static string? ReadOptional(BinaryReader r) => r.ReadBoolean() ? r.ReadString() : null;

    /// <summary>The reader is at its record's end: bytes past it are refused (<paramref name="what"/> names the record).</summary>
    internal static void End(BinaryReader r, string what)
    {
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException($"{what} has bytes past its end");
    }

    // ------------------------------------------- every field of a record

    /// <summary>
    /// A record written whole, every instance field of it in declaration order, those of what it holds the same way: a
    /// crossing with its ends and their deck flights, a staircase's plan, a run with its pieces. A field added to one of them
    /// is written too, so nothing the island's next step reads is left out by a hand-written list. Its kinds: numbers,
    /// booleans, strings, enums, points, nullables, tuples and other structs, arrays and lists, records of fields; a staircase
    /// kit by its number (<see cref="StairKit.Numbered"/>: one of the build's kits, never a copy). Anything else (a dictionary,
    /// a delegate, an interface) is refused when met, and by <see cref="Shape"/> before anything is written, so a field of such
    /// a kind cannot go unkept. The fields <see cref="MadeAgain"/> names are what the network's plans set as it is shown: none
    /// is set while an island is hidden, and a capture that finds one set is refused rather than written without it.
    /// </summary>
    internal static void WriteFields<T>(BinaryWriter w, T value) => Write(w, typeof(T), value);

    /// <summary>A record <see cref="WriteFields"/> wrote, read back as new objects.</summary>
    internal static T ReadFields<T>(BinaryReader r) => (T)Read(r, typeof(T))!;

    /// <summary>A list of records, each written whole (<see cref="WriteFields"/>), in its order.</summary>
    internal static void WriteRecords<T>(BinaryWriter w, IReadOnlyList<T> list) { w.Write(list.Count); foreach (T item in list) WriteFields(w, item); }

    /// <summary>A list <see cref="WriteRecords"/> wrote.</summary>
    internal static List<T> ReadRecords<T>(BinaryReader r)
    {
        int n = Count(r, 1);
        var list = new List<T>(n);
        for (int i = 0; i < n; i++) list.Add(ReadFields<T>(r));
        return list;
    }

    /// <summary>The fields not kept, by their type and name: what the network's structure plans set on a piece as it is shown
    /// (StructurePlans: its site, its crossing or staircase, the zones its structure covers), made again then.</summary>
    private static readonly HashSet<(Type, string)> MadeAgain = new()
    {
        (typeof(StructurePiece), nameof(StructurePiece.Site)),
        (typeof(StructurePiece), nameof(StructurePiece.Crossing)),
        (typeof(StructurePiece), nameof(StructurePiece.Staircase)),
        (typeof(StructurePiece), nameof(StructurePiece.StructureZones)),
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, FieldInfo[]> s_fields = new();

    /// <summary>A type's instance fields in declaration order.</summary>
    internal static FieldInfo[] FieldsOf(Type t) => s_fields.GetOrAdd(t, type => type
        .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .OrderBy(f => f.MetadataToken).ToArray());

    /// <summary>Whether a field is written (not one <see cref="MadeAgain"/> names).</summary>
    internal static bool Kept(FieldInfo f) => !MadeAgain.Contains((f.DeclaringType!, f.Name));

    private static Type? ListItem(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0] : null;

    /// <summary>Whether <paramref name="t"/> is written as a record of its fields: a class or struct of this assembly that is not
    /// a collection, a delegate or abstract, or a value tuple.</summary>
    private static bool Record(Type t) =>
        (t.Assembly == typeof(CheckpointCodec).Assembly && !typeof(Delegate).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract
            && !typeof(IEnumerable).IsAssignableFrom(t))
        || (t.IsValueType && t.IsGenericType && t.FullName!.StartsWith("System.ValueTuple`", StringComparison.Ordinal));

    private static bool Plain(Type t) =>
        t.IsPrimitive || t == typeof(string) || t.IsEnum || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector2s) || t == typeof(StairKit);

    private static void Write(BinaryWriter w, Type t, object? v)
    {
        if (t == typeof(int)) { w.Write((int)v!); return; }
        if (t == typeof(float)) { w.Write((float)v!); return; }
        if (t == typeof(bool)) { w.Write((bool)v!); return; }
        if (t == typeof(double)) { w.Write((double)v!); return; }
        if (t == typeof(long)) { w.Write((long)v!); return; }
        if (t == typeof(byte)) { w.Write((byte)v!); return; }
        if (t == typeof(short)) { w.Write((short)v!); return; }
        if (t == typeof(Vector2)) { WriteVector2(w, (Vector2)v!); return; }
        if (t == typeof(Vector3)) { WriteVector3(w, (Vector3)v!); return; }
        if (t == typeof(Vector2s)) { var z = (Vector2s)v!; w.Write(z.x); w.Write(z.y); return; }
        if (t.IsEnum) { w.Write(Convert.ToInt64(v)); return; }
        if (Nullable.GetUnderlyingType(t) is Type under) { w.Write(v != null); if (v != null) Write(w, under, v); return; }
        if (!t.IsValueType) { w.Write(v != null); if (v == null) return; }
        if (t == typeof(string)) { w.Write((string)v!); return; }
        if (t == typeof(StairKit)) { w.Write(((StairKit)v!).Number); return; }
        if (t.IsArray && t.GetArrayRank() == 1)
        {
            var array = (Array)v!; Type item = t.GetElementType()!;
            w.Write(array.Length); foreach (object? o in array) Write(w, item, o);
            return;
        }
        if (ListItem(t) is Type listItem)
        {
            var list = (IList)v!;
            w.Write(list.Count); foreach (object? o in list) Write(w, listItem, o);
            return;
        }
        if (!Record(t)) throw new NotSupportedException($"a checkpoint does not keep a {t}");
        foreach (FieldInfo f in FieldsOf(t))
        {
            object? value = f.GetValue(v);
            if (Kept(f)) Write(w, f.FieldType, value);
            else if (value != null) throw new InvalidOperationException($"{t.Name}.{f.Name} is set: a checkpoint keeps none (made again as the island is shown)");
        }
    }

    private static object? Read(BinaryReader r, Type t)
    {
        if (t == typeof(int)) return r.ReadInt32();
        if (t == typeof(float)) return r.ReadSingle();
        if (t == typeof(bool)) return r.ReadBoolean();
        if (t == typeof(double)) return r.ReadDouble();
        if (t == typeof(long)) return r.ReadInt64();
        if (t == typeof(byte)) return r.ReadByte();
        if (t == typeof(short)) return r.ReadInt16();
        if (t == typeof(Vector2)) return ReadVector2(r);
        if (t == typeof(Vector3)) return ReadVector3(r);
        if (t == typeof(Vector2s)) return new Vector2s(r.ReadInt16(), r.ReadInt16());
        if (t.IsEnum) return Enum.ToObject(t, r.ReadInt64());
        if (Nullable.GetUnderlyingType(t) is Type under) return r.ReadBoolean() ? Read(r, under) : null;
        if (!t.IsValueType && !r.ReadBoolean()) return null;
        if (t == typeof(string)) return r.ReadString();
        if (t == typeof(StairKit)) { int number = r.ReadInt32(); return StairKit.Numbered(number) ?? throw new InvalidDataException($"no staircase kit {number}"); }
        if (t.IsArray && t.GetArrayRank() == 1)
        {
            Type item = t.GetElementType()!;
            var array = Array.CreateInstance(item, Count(r, 1));
            for (int i = 0; i < array.Length; i++) array.SetValue(Read(r, item), i);
            return array;
        }
        if (ListItem(t) is Type listItem)
        {
            int n = Count(r, 1);
            var list = (IList)Activator.CreateInstance(t, n)!;
            for (int i = 0; i < n; i++) list.Add(Read(r, listItem));
            return list;
        }
        if (!Record(t)) throw new NotSupportedException($"a checkpoint does not keep a {t}");
        object o = Uninitialized(t);
        foreach (FieldInfo f in FieldsOf(t)) if (Kept(f)) f.SetValue(o, Read(r, f.FieldType));
        return o;
    }

    /// <summary>A new object of <paramref name="t"/> with no constructor run (every field then set by its reader).</summary>
    internal static object Uninitialized(Type t) =>
#if NETFRAMEWORK
        System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
#else
        System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
#endif

    /// <summary>
    /// The shape of <paramref name="roots"/> as <see cref="WriteFields"/> writes them: every field's name and type, kept or
    /// not, those of the records it holds too, hashed (FNV-1a). An image stamps it, and one of another shape (a build whose
    /// records have other fields) is refused, never read field by field into the wrong ones. Throws on a kind it does not keep.
    /// </summary>
    internal static long Shape(params Type[] roots)
    {
        var text = new System.Text.StringBuilder();
        var seen = new HashSet<Type>();
        void Of(Type t)
        {
            if (!seen.Add(t)) return;
            text.Append(t.FullName).Append('{');
            if (Plain(t)) { if (t.IsEnum) text.Append(Enum.GetUnderlyingType(t).Name); }
            else if (Nullable.GetUnderlyingType(t) is Type under) Of(under);
            else if (t.IsArray && t.GetArrayRank() == 1) Of(t.GetElementType()!);
            else if (ListItem(t) is Type item) Of(item);
            else if (!Record(t)) throw new NotSupportedException($"a checkpoint does not keep a {t}");
            else
                foreach (FieldInfo f in FieldsOf(t))
                {
                    text.Append(f.Name).Append(':').Append(f.FieldType.FullName).Append(Kept(f) ? ';' : '-');
                    if (Kept(f)) Of(f.FieldType);
                }
            text.Append('}');
        }
        foreach (Type root in roots) Of(root);
        ulong hash = FnvStart;
        foreach (char c in text.ToString()) hash = FnvStep(hash, c);
        return unchecked((long)hash);
    }

    private const ulong FnvStart = 14695981039346656037UL;
    private static ulong FnvStep(ulong hash, uint value) => (hash ^ value) * 1099511628211UL;

    /// <summary>The FNV-1a hash of the first <paramref name="count"/> of <paramref name="bytes"/>: a checkpoint file's checksum
    /// (CheckpointStore), a run's saved settings' (StagedQueueRecord.RulesHash).</summary>
    internal static long Fnv(byte[] bytes, int count)
    {
        ulong hash = FnvStart;
        for (int i = 0; i < count; i++) hash = FnvStep(hash, bytes[i]);
        return unchecked((long)hash);
    }
}
