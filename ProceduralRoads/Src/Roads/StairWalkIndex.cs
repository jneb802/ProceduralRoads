using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The stored walking boxes (<see cref="StairRun.Clearances"/>) of the staircases any of whose planned pieces may be laid, by the zone
/// each one's middle stands in: what a zone's vegetation (StairStructures.AddWalksNear) and rocks (StairStructures.AddClearances) read,
/// without going over every staircase. Kept and dropped with the plans' buildable staircases (<see cref="StructurePlans.StairWalks"/>):
/// an island joining the plans adds its own. It holds which box of which staircase, not the boxes.
/// </summary>
internal sealed class StairWalkIndex
{
    private readonly Dictionary<Vector2s, List<(StairRun run, int box)>> m_byZone = new();
    /// <summary>Each staircase's turn: of two with the same ends (StairStructures.CompareCanonical), the one added first is read first.</summary>
    private readonly Dictionary<StairRun, int> m_turn = new();
    private float m_widest;

#if ROADS_TESTS
    /// <summary>How many boxes have been put in an index, and how many <see cref="In"/> has given.</summary>
    internal static long AddedForTests, GivenForTests;
#endif

    /// <summary><paramref name="run"/>'s boxes among the rest.</summary>
    internal void Add(StairRun run)
    {
        m_turn.Add(run, m_turn.Count);
        m_widest = Mathf.Max(m_widest, run.Width);
        for (int i = 0; i < run.Clearances.Count; i++)
        {
            Vector2s zone = ZoneSystem.GetZone(run.Clearances[i].Centre);
            if (!m_byZone.TryGetValue(zone, out var here)) m_byZone[zone] = here = new List<(StairRun, int)>();
            here.Add((run, i));
        }
#if ROADS_TESTS
        AddedForTests += run.Clearances.Count;
#endif
    }

    /// <summary>The zones any box's middle stands in.</summary>
    internal IReadOnlyCollection<Vector2s> Zones => m_byZone.Keys;

    /// <summary>The boxes whose middle stands in <paramref name="zones"/> (each named once), staircase by staircase in their canonical
    /// order, whichever joined first.</summary>
    internal List<(StairRun run, StairClearance box)> In(IEnumerable<Vector2s> zones)
    {
        var at = new List<(StairRun run, int box)>();
        foreach (Vector2s zone in zones)
            if (m_byZone.TryGetValue(zone, out var here)) at.AddRange(here);
        at.Sort((a, b) =>
        {
            if (ReferenceEquals(a.run, b.run)) return a.box.CompareTo(b.box);
            int c = StairStructures.CompareCanonical(a.run, b.run);
            return c != 0 ? c : m_turn[a.run].CompareTo(m_turn[b.run]);
        });
#if ROADS_TESTS
        GivenForTests += at.Count;
#endif
        return at.ConvertAll(b => (b.run, b.run.Clearances[b.box]));
    }

    /// <summary>The boxes of the zones within <paramref name="reach"/> and the widest staircase of <paramref name="c"/>, by staircase:
    /// every box a row near it is made of (StairStructures.RowsOf) among them.</summary>
    internal IEnumerable<(StairRun run, List<StairClearance> boxes)> Near(Vector2 c, float reach)
    {
        if (m_byZone.Count == 0) yield break;
        var (x0, x1, y0, y1) = RoadConstants.ZonesWithin(c, reach + m_widest);
        var zones = new List<Vector2s>();
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++) zones.Add(new Vector2s(x, y));
        StairRun? run = null;
        var boxes = new List<StairClearance>();
        foreach (var (of, box) in In(zones))
        {
            if (!ReferenceEquals(of, run))
            {
                if (run != null) yield return (run, boxes);
                run = of;
                boxes = new List<StairClearance>();
            }
            boxes.Add(box);
        }
        if (run != null) yield return (run, boxes);
    }
}
