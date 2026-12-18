using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one answer to "which islands may road_regen_islands build again?": only unexplored islands, an explored
/// one always refused, and an island with any manual road kept whatever its zones. Pure: islands as the
/// current detector finds them (RoadIslandDetector), the zones the world has generated (NetworkCutoff.Explored) and the laid
/// roads (RoadSpatialGrid.ReadLaidRoads), nothing read from the game.
/// </summary>
public static class IslandRegenPlan
{
    /// <summary>How much of an island players have explored.</summary>
    public enum Explored
    {
        /// <summary>None of its zones generated: its roads may be dropped and built again.</summary>
        None,
        /// <summary>Some of its zones generated, not every one its roads reach: kept as it is.</summary>
        Partly,
        /// <summary>Every zone its roads reach generated (with no road, every zone of it): kept as it is.</summary>
        Fully,
    }

    /// <summary>One island's class.</summary>
    public readonly struct IslandClass
    {
        public readonly Island Island;
        public readonly Explored Explored;
        /// <summary>Its zones, and how many of them are generated.</summary>
        public readonly int Zones, Generated;
        /// <summary>The laid roads' length on it, in kilometres (each stretch counted on the island its middle is on).</summary>
        public readonly float Km;
        /// <summary>How many manual roads (RoadSpatialGrid.LaidRoadRead.Manual) have a point on it.</summary>
        public readonly int ManualRoads;
        public IslandClass(Island island, Explored explored, int zones, int generated, float km, int manualRoads)
        { Island = island; Explored = explored; Zones = zones; Generated = generated; Km = km; ManualRoads = manualRoads; }
        /// <summary>Whether road_regen_islands leaves it as it is: any of its zones generated, or any manual road on it (a road a
        /// player asked for is never dropped).</summary>
        public bool Kept => Explored != Explored.None || ManualRoads > 0;
        /// <summary>Why it is kept, for an operator's line; null when it is not.</summary>
        public string? WhyKept => !Kept ? null
            : ManualRoads > 0 ? $"island {Island.Id} has {ManualRoads} manual road(s)"
            : $"island {Island.Id} has {Generated} of its {Zones} zone(s) explored";
    }

    /// <summary>
    /// Each of <paramref name="islands"/> classed by <paramref name="generated"/> (the zones the world has generated) and
    /// <paramref name="roads"/> (the laid roads, in any order).
    /// </summary>
    public static List<IslandClass> Classify(IReadOnlyList<Island> islands, ICollection<Vector2s> generated,
        IReadOnlyList<RoadSpatialGrid.LaidRoadRead> roads)
    {
        var classes = new List<IslandClass>(islands.Count);
        foreach (Island island in islands)
        {
            HashSet<Vector2s> zones = island.Zones();
            int done = 0;
            foreach (Vector2s z in zones) if (generated.Contains(z)) done++;
            var roadZones = new HashSet<Vector2s>();
            float metres = 0f;
            int manual = 0;
            foreach (RoadSpatialGrid.LaidRoadRead road in roads)
            {
                bool on = false;
                foreach (Vector3[] piece in road.Pieces)
                    for (int i = 0; i < piece.Length; i++)
                    {
                        if (!island.ContainsPoint(piece[i].x, piece[i].z)) continue;
                        on = true;
                        roadZones.Add(ZoneSystem.GetZone(piece[i]));
                        if (i + 1 < piece.Length && island.ContainsPoint((piece[i].x + piece[i + 1].x) / 2f, (piece[i].z + piece[i + 1].z) / 2f))
                            metres += Vector2.Distance(new Vector2(piece[i].x, piece[i].z), new Vector2(piece[i + 1].x, piece[i + 1].z));
                    }
                if (on && road.Manual) manual++;
            }
            Explored explored = done == 0 ? Explored.None
                : roadZones.Count > 0 ? (AllIn(roadZones, generated) ? Explored.Fully : Explored.Partly)
                : done == zones.Count ? Explored.Fully : Explored.Partly;
            classes.Add(new IslandClass(island, explored, zones.Count, done, metres / 1000f, manual));
        }
        return classes;
    }

    private static bool AllIn(HashSet<Vector2s> zones, ICollection<Vector2s> generated)
    {
        foreach (Vector2s z in zones) if (!generated.Contains(z)) return false;
        return true;
    }

    /// <summary>The islands road_regen_islands builds again when no island is named, of <paramref name="found"/> (the current
    /// detector's): every one Classify does not keep. The generation then builds only those its whole-world selection chooses
    /// (RoadNetworkGenerator.IslandSet.Chosen).</summary>
    public static List<Island> Unexplored(IReadOnlyList<Island> found, ICollection<Vector2s> generated,
        IReadOnlyList<RoadSpatialGrid.LaidRoadRead> roads)
    {
        var picked = new List<Island>();
        foreach (IslandClass c in Classify(found, generated, roads))
            if (!c.Kept) picked.Add(c.Island);
        return picked;
    }

    /// <summary>The one-line summary of what road_regen_islands builds again and keeps: islands and km per class.</summary>
    public static string Preview(IReadOnlyList<IslandClass> classes)
    {
        int none = 0, partly = 0, fully = 0, manual = 0;
        float noneKm = 0f, keptKm = 0f;
        foreach (IslandClass c in classes)
        {
            if (!c.Kept) { none++; noneKm += c.Km; continue; }
            keptKm += c.Km;
            if (c.Explored == Explored.Partly) partly++;
            else if (c.Explored == Explored.Fully) fully++;
            else manual++;
        }
        return System.FormattableString.Invariant(
            $"{none} unexplored island(s) ({noneKm:F1} km of road) can be built again; kept as they are: {partly} partly and {fully} fully explored island(s), {manual} unexplored with a manual road ({keptKm:F1} km)");
    }
}
