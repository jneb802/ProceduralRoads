using System;
using System.IO;

namespace ProceduralRoads;

/// <summary>
/// A fingerprint of one zone's saved terrain, so two runs can be compared by
/// their data instead of by eye.
///
/// The payload is the game's own: TerrainComp.Save compresses a ZPackage of
///   [int version][int operations][Vector3 lastOpPoint][float lastOpRadius]
///   [int n] then per vertex [bool modified] and, if modified,
///   [float levelDelta][float smoothDelta],
///   [int m] then per texel [bool modified] and, if modified, [float r,g,b,a].
/// ZPackage writes through a BinaryWriter, so a BinaryReader reads it back.
///
/// The hashes cover only what the roads write -- which vertices and texels
/// changed and to what -- and leave out the operation count and last operation
/// point, which record how the terrain was edited rather than how it ended up.
/// </summary>
public static partial class TerrainFingerprint
{
    public readonly struct Summary
    {
        public readonly int Operations;
        public readonly int HeightVertices;
        public readonly int ModifiedHeights;
        public readonly double LevelSum;
        public readonly double SmoothSum;
        public readonly int PaintTexels;
        public readonly int ModifiedPaint;
        public readonly uint HeightHash;
        public readonly uint PaintHash;

        public Summary(int operations, int heightVertices, int modifiedHeights, double levelSum, double smoothSum,
            int paintTexels, int modifiedPaint, uint heightHash, uint paintHash)
        {
            Operations = operations;
            HeightVertices = heightVertices;
            ModifiedHeights = modifiedHeights;
            LevelSum = levelSum;
            SmoothSum = smoothSum;
            PaintTexels = paintTexels;
            ModifiedPaint = modifiedPaint;
            HeightHash = heightHash;
            PaintHash = paintHash;
        }

        public override string ToString() =>
            $"ops {Operations} heights {ModifiedHeights}/{HeightVertices} sumLevel {LevelSum:F3} " +
            $"sumSmooth {SmoothSum:F3} hHash {HeightHash:x8} paint {ModifiedPaint}/{PaintTexels} pHash {PaintHash:x8}";
    }

    /// <summary>A float's bits, the same on every runtime (no unsafe, no GetHashCode): <see cref="FloatBits.ToInt"/>.</summary>
    internal static int Bits(float value) => FloatBits.ToInt(value);
}
