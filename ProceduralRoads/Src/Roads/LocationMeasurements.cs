using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ProceduralRoads;

/// <summary>Only the copied TerrainModifier values survive a restart. The world still supplies
/// every location and Roads rebuilds the spatial index. A miss replaces the entire snapshot.</summary>
internal sealed class LocationMeasurements
{
    private const int Format = 1, Limit = 16 * 1024 * 1024;
    private readonly string path;
    private readonly byte[] key;

    internal LocationMeasurements(string directory, long world, IEnumerable<string> inputs, string plugins, string config)
    {
        path = Path.Combine(directory, "ProceduralRoads-" + world + ".bin");
        using SHA256 hash = SHA256.Create();
        using MemoryStream bytes = new();
        using BinaryWriter writer = new(bytes);
        writer.Write(Format);
        writer.Write(world);
        foreach (string input in inputs.OrderBy(x => x, StringComparer.Ordinal)) writer.Write(input);
        // Bundle names have no standard extension. Also detect replacements with the same
        // name, version, length and modification time. Never use the file times as identity.
        foreach (string root in new[] { plugins, config })
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                writer.Write(file);
                // BepInEx regenerates comments including random default IDs. The setting
                // below each comment is authoritative. Keep every value, including inline #.
                if (root == config && Path.GetExtension(file).Equals(".cfg", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string line in File.ReadLines(file))
                        if (!line.TrimStart().StartsWith("#", StringComparison.Ordinal)) writer.Write(line);
                    writer.Write(string.Empty);
                    continue;
                }
                using FileStream stream = File.OpenRead(file);
                writer.Write(hash.ComputeHash(stream));
            }
        key = hash.ComputeHash(bytes.ToArray());
    }

    internal Dictionary<string, (float Radius, LevelOp[] Ops)>? Read()
    {
        if (!File.Exists(path)) return null;
        using FileStream file = File.OpenRead(path);
        if (file.Length < 64 || file.Length > Limit) return null;
        using BinaryReader reader = new(file);
        using SHA256 hash = SHA256.Create();
        byte[] digest = reader.ReadBytes(32);
        byte[] payload = reader.ReadBytes((int)file.Length - 32);
        if (!digest.SequenceEqual(hash.ComputeHash(payload))) return null;
        using MemoryStream bytes = new(payload);
        using BinaryReader data = new(bytes);
        if (!key.SequenceEqual(data.ReadBytes(key.Length))) return null;
        Dictionary<string, (float, LevelOp[])> result = new();
        while (bytes.Position < bytes.Length)
        {
            string name = data.ReadString();
            float radius = data.ReadSingle();
            int count = data.ReadInt32();
            if (count < 0 || count > (bytes.Length - bytes.Position) / 29) return null;
            LevelOp[] ops = new LevelOp[count];
            for (int i = 0; i < count; i++)
                ops[i] = new LevelOp(data.ReadSingle(), data.ReadSingle(), data.ReadSingle(), data.ReadSingle(),
                    data.ReadBoolean(), data.ReadSingle(), data.ReadSingle(), data.ReadInt32());
            result.Add(name, (radius, ops));
        }
        return result;
    }

    internal void Save(IEnumerable<string> names, IReadOnlyDictionary<string, float> radii,
        IReadOnlyDictionary<string, IReadOnlyList<LevelOp>> operations)
    {
        using MemoryStream bytes = new();
        using BinaryWriter writer = new(bytes);
        writer.Write(key);
        foreach (string name in names)
        {
            writer.Write(name);
            writer.Write(radii[name]);
            writer.Write(operations[name].Count);
            foreach (LevelOp op in operations[name])
            {
                writer.Write(op.OffsetX); writer.Write(op.OffsetZ); writer.Write(op.Height);
                writer.Write(op.Radius); writer.Write(op.Square); writer.Write(op.SmoothRadius);
                writer.Write(op.SmoothPower); writer.Write(op.SortOrder);
            }
            if (bytes.Length + 32 > Limit) return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using SHA256 hash = SHA256.Create();
            byte[] payload = bytes.ToArray();
            using (BinaryWriter output = new(File.Open(temp, FileMode.CreateNew, FileAccess.Write)))
            {
                output.Write(hash.ComputeHash(payload));
                output.Write(payload);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
