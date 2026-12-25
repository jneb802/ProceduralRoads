using System;
using System.Collections.Generic;
using System.IO;

namespace ProceduralRoads;

/// <summary>
/// The bytes of a saved record made of many parts, each kept as last written: a part never changes once it is made (a road grid
/// cell's points, a placed location's record, a laid road, a staircase as settled: replaced, never edited), so the next save writes only the parts it has not
/// written before and copies the rest. The bytes are exactly those of writing every part afresh. With nothing changed the same
/// array comes back, which nobody may write into: the saved object holds it. Any thread, and none waits for another: each writes
/// from what was kept as it began, and what it wrote is kept only where nothing else was kept, or let go of, meanwhile. Ahead of a
/// save the new parts alone are written (<see cref="SavedParts{T}.Keep"/>); only a save joins them into the whole record.
/// </summary>
internal static class SavedParts
{
#if ROADS_TESTS
    /// <summary>Called on the writing thread as a record begins to be written.</summary>
    internal static Action? WritingForTests;
    /// <summary>How many parts were written afresh.</summary>
    internal static int PartsWrittenForTests;
    /// <summary>How many bytes of records, or of new parts, were made and kept.</summary>
    internal static long BytesKeptForTests;
#endif
}

/// <inheritdoc cref="SavedParts"/>
internal sealed class SavedParts<T> where T : class
{
    /// <summary>A record as last joined, and where each part's bytes are: in it, or in those written since (<see cref="Keep"/>). Never
    /// changed once made.</summary>
    private sealed class Last
    {
        internal readonly Dictionary<T, (byte[] bytes, int at, int length)> At = new();
        internal readonly byte[] Bytes = Array.Empty<byte>(), Head = Array.Empty<byte>(), Tail = Array.Empty<byte>();
        internal Last() { }
        internal Last(Dictionary<T, (byte[] bytes, int at, int length)> at, byte[] bytes, byte[] head, byte[] tail) { At = at; Bytes = bytes; Head = head; Tail = tail; }
    }
    private Last m_last = new();

    /// <summary>Where the bytes of each of <paramref name="parts"/> are: as <paramref name="last"/> kept them, the new ones written now by
    /// <paramref name="write"/>, into one array of their own (no longer than they are where it is <paramref name="kept"/>).</summary>
    private static (byte[] bytes, int at, int length)[] Written(Last last, IReadOnlyList<T> parts, Action<BinaryWriter, T> write, bool kept, out bool any)
    {
#if ROADS_TESTS
        SavedParts.WritingForTests?.Invoke();
#endif
        var from = new (byte[] bytes, int at, int length)[parts.Count];
        var fresh = new List<int>();
        using var written = new MemoryStream();
        using var writer = new BinaryWriter(written);
        for (int i = 0; i < parts.Count; i++)
        {
            if (last.At.TryGetValue(parts[i], out from[i])) continue;
            fresh.Add(i);
            int at = (int)written.Length;
            write(writer, parts[i]);
            writer.Flush();
            from[i] = (Array.Empty<byte>(), at, (int)written.Length - at);
        }
        any = fresh.Count > 0;
        if (!any) return from;
        byte[] now = kept ? written.ToArray() : written.GetBuffer();
        foreach (int i in fresh) from[i].bytes = now;
#if ROADS_TESTS
        System.Threading.Interlocked.Add(ref SavedParts.PartsWrittenForTests, fresh.Count);
        System.Threading.Interlocked.Add(ref SavedParts.BytesKeptForTests, now.Length);
#endif
        return from;
    }

    /// <summary>The new ones of <paramref name="parts"/> written ahead of the next <see cref="Bytes"/>, which then writes none of them; the
    /// record is not joined.</summary>
    internal void Keep(IReadOnlyList<T> parts, Action<BinaryWriter, T> write)
    {
        Last last = System.Threading.Volatile.Read(ref m_last);
        var from = Written(last, parts, write, kept: true, out bool any);
        if (!any) return;
        var where = new Dictionary<T, (byte[] bytes, int at, int length)>(parts.Count);
        for (int i = 0; i < parts.Count; i++) where[parts[i]] = from[i];
        System.Threading.Interlocked.CompareExchange(ref m_last, new Last(where, last.Bytes, last.Head, last.Tail), last);
    }

    /// <summary>The record: <paramref name="head"/> (given the length of all parts), <paramref name="parts"/> in order, each
    /// written by <paramref name="write"/> where it is new, then <paramref name="tail"/>.</summary>
    internal byte[] Bytes(IReadOnlyList<T> parts, Action<BinaryWriter, T> write, Func<int, byte[]> head, byte[] tail)
    {
        Last last = System.Threading.Volatile.Read(ref m_last);
        var from = Written(last, parts, write, kept: false, out _);
        int length = 0;
        bool same = parts.Count == last.At.Count;
        foreach (var part in from)
        {
            same &= ReferenceEquals(part.bytes, last.Bytes) && part.at == last.Head.Length + length;
            length = checked(length + part.length);
        }
        byte[] start = head(length);
        if (same && Equal(start, last.Head) && Equal(tail, last.Tail) && last.Bytes.Length > 0) return last.Bytes;
        var bytes = new byte[checked(start.Length + length + tail.Length)];
#if ROADS_TESTS
        System.Threading.Interlocked.Add(ref SavedParts.BytesKeptForTests, bytes.Length);
#endif
        Buffer.BlockCopy(start, 0, bytes, 0, start.Length);
        var where = new Dictionary<T, (byte[] bytes, int at, int length)>(parts.Count);
        int to = start.Length;
        for (int i = 0; i < parts.Count; i++)
        {
            Buffer.BlockCopy(from[i].bytes, from[i].at, bytes, to, from[i].length);
            where[parts[i]] = (bytes, to, from[i].length);
            to += from[i].length;
        }
        Buffer.BlockCopy(tail, 0, bytes, to, tail.Length);
        System.Threading.Interlocked.CompareExchange(ref m_last, new Last(where, bytes, start, tail), last);
        return bytes;
    }

    /// <summary>Nothing kept: the network it was written for is gone.</summary>
    internal void Clear() => System.Threading.Volatile.Write(ref m_last, new Last());

    private static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
