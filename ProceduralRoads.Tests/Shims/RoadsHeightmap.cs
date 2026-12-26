// Roads' part of the Heightmap double (Valheim.Testing.Doubles): the rebuild uses the mod's own base height
// and runs its terrain seam, exactly as the production Harmony prefix does in the game.
using System.Collections.Generic;

public partial class Heightmap
{
    public bool IsDistantLod => false;
    /// <summary>What an unpainted vertex shows: the generated build's mask, or where a test set none, what its compiler began with.</summary>
    public UnityEngine.Color GetPaintMask(int x, int y)
    {
        int i = y * (m_width + 1) + x;
        return m_buildData is { } build ? build.m_baseMask[i] : m_terrainComp!.m_paintMask[i];
    }
    partial void ModBaseHeight(float wx, float wz, ref float height) =>
        height = ProceduralRoads.BiomeBlendedHeight.GetBlendedHeight(wx, wz, WorldGenerator.instance);
    // No compiler deltas have been added to these location-shaped heights yet.
    partial void ModTerrainPass(List<float> heights) =>
        ProceduralRoads.RoadTerrainModifier.ApplyPendingTerrain(m_terrainComp!, this, heights, ProceduralRoads.Tests.TestRecord.Current);
}
