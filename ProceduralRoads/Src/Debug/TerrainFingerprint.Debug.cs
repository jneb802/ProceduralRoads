using System;
using System.IO;

namespace ProceduralRoads;

public static partial class TerrainFingerprint
{
    private static void Mix(ref uint hash, int value)
    {
        unchecked
        {
            hash ^= (uint)value;
            hash *= 16777619u;
        }
    }

    public static bool TryRead(byte[] payload, out Summary summary, out string error)
    {
        summary = default;
        error = "";
        try
        {
            using var stream = new MemoryStream(payload);
            using var reader = new BinaryReader(stream);
            reader.ReadInt32(); // format version
            int operations = reader.ReadInt32();
            reader.ReadSingle(); reader.ReadSingle(); reader.ReadSingle(); // last operation point
            reader.ReadSingle(); // last operation radius

            int heightVertices = reader.ReadInt32();
            if (heightVertices < 0 || heightVertices > 1_000_000)
            {
                error = $"height array length {heightVertices}";
                return false;
            }
            uint heightHash = 2166136261u;
            int modifiedHeights = 0;
            double levelSum = 0, smoothSum = 0;
            for (int i = 0; i < heightVertices; i++)
            {
                if (!reader.ReadBoolean())
                    continue;
                float level = reader.ReadSingle();
                float smooth = reader.ReadSingle();
                modifiedHeights++;
                levelSum += level;
                smoothSum += smooth;
                Mix(ref heightHash, i);
                Mix(ref heightHash, Bits(level));
                Mix(ref heightHash, Bits(smooth));
            }

            int paintTexels = reader.ReadInt32();
            if (paintTexels < 0 || paintTexels > 1_000_000)
            {
                error = $"paint array length {paintTexels}";
                return false;
            }
            uint paintHash = 2166136261u;
            int modifiedPaint = 0;
            for (int i = 0; i < paintTexels; i++)
            {
                if (!reader.ReadBoolean())
                    continue;
                modifiedPaint++;
                Mix(ref paintHash, i);
                for (int channel = 0; channel < 4; channel++)
                    Mix(ref paintHash, Bits(reader.ReadSingle()));
            }

            summary = new Summary(operations, heightVertices, modifiedHeights, levelSum, smoothSum,
                paintTexels, modifiedPaint, heightHash, paintHash);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
