using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

public class Island
{
    public int Id { get; set; }
    public Vector2 Center { get; set; }
    public Vector2 Min { get; set; }
    public Vector2 Max { get; set; }
    public int CellCount { get; set; }
    public float ApproxArea { get; set; }
    public List<Vector2Int> Cells { get; set; } = new();
    public float CellSize { get; set; }
    public float WorldOffset { get; set; }
    
    private Land? _land;

    /// <summary>Which cells of the box round them are the island's, a bit each.</summary>
    private sealed class Land
    {
        private readonly int m_x, m_z, m_width, m_depth;
        private readonly ulong[] m_bits;
        internal Land(List<Vector2Int> cells)
        {
            if (cells.Count == 0) { m_bits = System.Array.Empty<ulong>(); return; }
            (int x, int z) = (int.MinValue, int.MinValue);
            (m_x, m_z) = (int.MaxValue, int.MaxValue);
            foreach (Vector2Int c in cells)
            {
                if (c.x < m_x) m_x = c.x;
                if (c.x > x) x = c.x;
                if (c.y < m_z) m_z = c.y;
                if (c.y > z) z = c.y;
            }
            (m_width, m_depth) = (x - m_x + 1, z - m_z + 1);
            m_bits = new ulong[((long)m_width * m_depth + 63) / 64];
            foreach (Vector2Int c in cells)
            {
                long at = (long)(c.y - m_z) * m_width + (c.x - m_x);
                m_bits[at >> 6] |= 1UL << (int)(at & 63);
            }
        }
        internal bool Contains(int x, int z)
        {
            x -= m_x; z -= m_z;
            if (x < 0 || z < 0 || x >= m_width || z >= m_depth) return false;
            long at = (long)z * m_width + x;
            return (m_bits[at >> 6] & 1UL << (int)(at & 63)) != 0;
        }
    }
    
    /// <summary>Whether the point is in one of the island's cells: the cell nearest it, half a cell either side of the
    /// cell's centre. <see cref="Min"/> and <see cref="Max"/> are the outermost cells' centres, so the quick box test
    /// reaches half a cell past them, as far as those cells do.</summary>
    public bool ContainsPoint(float worldX, float worldZ)
    {
        float half = CellSize * 0.5f;
        if (worldX < Min.x - half || worldX > Max.x + half || worldZ < Min.y - half || worldZ > Max.y + half)
            return false;
        
        Land land = _land ??= new Land(Cells);
        int cellX = Mathf.RoundToInt((worldX + WorldOffset) / CellSize);
        int cellZ = Mathf.RoundToInt((worldZ + WorldOffset) / CellSize);
        return land.Contains(cellX, cellZ);
    }
    
    public bool ContainsPoint(Vector3 worldPos) => ContainsPoint(worldPos.x, worldPos.z);

    /// <summary>Whether <paramref name="p"/> is in one of the island's cells or in a cell next to one: ground at the shore, whose own
    /// cell's centre may stand in the water.</summary>
    internal bool IsBeside(Vector2 p)
    {
        for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                if (ContainsPoint(p.x + x * CellSize, p.y + z * CellSize)) return true;
        return false;
    }

    /// <summary>The zones holding any of the island's cells (each cell is far smaller than a zone, so it lies in one): the
    /// land road_regen_islands builds in, every other zone being off the island.</summary>
    public HashSet<Vector2s> Zones()
    {
        var zones = new HashSet<Vector2s>();
        foreach (Vector2Int cell in Cells)
        {
            Vector2 p = CellToWorld(cell);
            zones.Add(ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y)));
        }
        return zones;
    }
    
    /// <summary>The same island, its cells shared (nobody changes them), what is worked out of them its own and not worked out yet.</summary>
    internal Island Apart()
    {
        var apart = (Island)MemberwiseClone();
        apart._land = null;
        return apart;
    }

    internal IEnumerable<bool> PrepareMembership(RoadPreparation preparation)
    {
        _land ??= new Land(Cells);
        preparation.Checkpoint(Cells.Count);
        yield return true;
    }

    public Vector2 CellToWorld(Vector2Int cell) => IslandDetector.CellToWorld(cell, CellSize, WorldOffset);

}

public static class IslandDetector
{
    
    public static Vector2 CellToWorld(Vector2Int cell, float cellSize, float worldOffset)
    {
        return new Vector2(
            cell.x * cellSize - worldOffset,
            cell.y * cellSize - worldOffset
        );
    }
    
    /// <summary>The grouping used by road generation, also exposed by road_islands.</summary>
    public static List<Island> DetectRoadIslands(RoadRules rules) => DetectRoadIslands(WorldGenerator.instance,rules);
    /// <summary><see cref="DetectRoadIslands(RoadRules)"/> of <paramref name="world"/>. Any thread.</summary>
    internal static List<Island> DetectRoadIslands(WorldGenerator world,RoadRules rules)
    {
        List<Island>? result=null;
        using var preparation=new RoadPreparation(p=>DetectRoadIslandsSteps(world,rules,p,value=>result=value));
        preparation.Drain(); return result!;
    }
    /// <summary>The islands, scanned to the world's land where the settings say (RoadRules.IslandScanToLand,
    /// <see cref="RoadIslandDetector.DetectSteps"/>'s toLand): the same islands, scanned faster on a world whose land lies near its
    /// centre. Off in the game, which scans the whole world; on in the unit suite (RoadRules.Plain), whose small worlds would
    /// otherwise each scan 6.25 M cells.</summary>
    internal static IEnumerable<bool> DetectRoadIslandsSteps(WorldGenerator world,RoadRules rules,
        RoadPreparation preparation,System.Action<List<Island>> complete)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        List<Island>? islands=null;
        foreach(var step in RoadIslandDetector.DetectSteps(world,preparation,value=>islands=value,rules:rules,toLand:rules.IslandScanToLand)) yield return step;
        DevBuild.Say($"Road island detection: {islands!.Count} groups at {RoadIslandDetector.SampleSpacing} m in {clock.Elapsed.TotalSeconds:F1}s");
        complete(islands);
    }

    public static string GetIslandSummary(Island island)
    {
        float width = island.Max.x - island.Min.x;
        float height = island.Max.y - island.Min.y;
        return $"Island {island.Id}: center=({island.Center.x:F0},{island.Center.y:F0}) " +
               $"size={width:F0}x{height:F0}m area≈{island.ApproxArea/1000000:F2}km² cells={island.CellCount}";
    }
}
