using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace ProceduralRoads.Tests;

/// <summary>A fixture of named records: a count, then each one's name, length and bytes, compressed.</summary>
internal static class RecordFixture
{
    internal static Dictionary<string, byte[]> Read(string name)
    {
        using var r = new BinaryReader(new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".bin.gz")), CompressionMode.Decompress));
        var records = new Dictionary<string, byte[]>();
        for (int n = r.ReadInt32(); n > 0; n--) { string record = r.ReadString(); records[record] = r.ReadBytes(r.ReadInt32()); }
        return records;
    }
}
