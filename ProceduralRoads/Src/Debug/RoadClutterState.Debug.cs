namespace ProceduralRoads;

/// <summary>Dev only: the clutter state's counts, for the road_clutter console command.</summary>
public static partial class RoadClutterState
{
    public static int DecidedZoneCount { get { lock (s_gate) return s_decidedZones.Count; } }

    public static int TotalGroupCount
    {
        get
        {
            lock (s_gate)
            {
                int count = 0;
                foreach (ClutterGroupPlan g in s_groupsById.Values)
                    if (!g.Retired) count++;
                return count;
            }
        }
    }

    public static int TotalPieceCount
    {
        get
        {
            lock (s_gate)
            {
                int count = 0;
                foreach (ClutterGroupPlan g in s_groupsById.Values)
                    if (!g.Retired) count += g.Pieces.Count;
                return count;
            }
        }
    }
}
