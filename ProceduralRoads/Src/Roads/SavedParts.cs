using System;
using System.Collections.Generic;
using System.IO;

namespace ProceduralRoads;

/// <summary>
/// The bytes of a saved record made of many parts, each kept as last written: a part never changes once it is made (a road grid
/// cell's points, a placed location's record: replaced, never edited), so the next save writes only the parts it has not
/// written before and copies the rest. The bytes are exactly those of writing every part afresh. With nothing changed the same
/// array comes back, which nobody may write into: the saved object holds it. One caller at a time (the caller's lock).
/// </summary>
internal sealed class SavedParts<T> where T : class
{
    private Dictionary<T, (int at, int length)> m_at = new();
    private byte[] m_bytes = Array.Empty<byte>(), m_head = Array.Empty<byte>(), m_tail = Array.Empty<byte>();

    /// <summary>The record: <paramref name="head"/> (given the length of all parts), <paramref name="parts"/> in order, each
    /// written by <paramref name="write"/> where it is new, then <paramref name="tail"/>.</summary>
    internal byte[] Bytes(IReadOnlyList<T> parts, Action<BinaryWriter, T> write, Func<int, byte[]> head, byte[] tail)
    {
        using var written = new MemoryStream();
        using var writer = new BinaryWriter(written);
        // Where each part's bytes are: at or past 0 in the last record, below 0 (complemented) in what is written now.
        var from = new (int at, int length)[parts.Count];
        int length = 0;
        bool same = parts.Count == m_at.Count;
        for (int i = 0; i < parts.Count; i++)
        {
            if (m_at.TryGetValue(parts[i], out var kept)) from[i] = kept;
            else
            {
                writer.Flush();
                int at = (int)written.Length;
                write(writer, parts[i]);
                writer.Flush();
                from[i] = (~at, (int)written.Length - at);
            }
            same &= from[i].at == m_head.Length + length;
            length = checked(length + from[i].length);
        }
        byte[] start = head(length);
        if (same && Equal(start, m_head) && Equal(tail, m_tail) && m_bytes.Length > 0) return m_bytes;
        var bytes = new byte[checked(start.Length + length + tail.Length)];
        Buffer.BlockCopy(start, 0, bytes, 0, start.Length);
        byte[] now = written.GetBuffer();
        var where = new Dictionary<T, (int at, int length)>(parts.Count);
        int to = start.Length;
        for (int i = 0; i < parts.Count; i++)
        {
            var (at, count) = from[i];
            Buffer.BlockCopy(at < 0 ? now : m_bytes, at < 0 ? ~at : at, bytes, to, count);
            where[parts[i]] = (to, count);
            to += count;
        }
        Buffer.BlockCopy(tail, 0, bytes, to, tail.Length);
        (m_at, m_bytes, m_head, m_tail) = (where, bytes, start, tail);
        return bytes;
    }

    /// <summary>Nothing kept: the network it was written for is gone.</summary>
    internal void Clear()
    {
        m_at = new();
        m_bytes = m_head = m_tail = Array.Empty<byte>();
    }

    private static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
