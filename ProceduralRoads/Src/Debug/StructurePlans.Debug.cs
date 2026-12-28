using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

public static partial class StructurePlans
{
    public static int PlannedPieceCount(Vector2s zone) => PlanFor(zone)?.Count ?? 0;

    public static int PlannedZoneCount
    {
        get
        {
            EnsurePlans();
            return s_plansByZone?.Count ?? 0;
        }
    }

    public static int TotalPlannedPieces
    {
        get
        {
            EnsurePlans();
            int total = 0;
            if (s_plansByZone != null)
                foreach (var kv in s_plansByZone)
                    total += kv.Value.Count;
            return total;
        }
    }
}
