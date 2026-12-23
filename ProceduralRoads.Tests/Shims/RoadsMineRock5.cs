using System.Collections.Generic;
using UnityEngine;

public static partial class ZDOVars
{
    public static readonly int s_health = "health".GetStableHashCode();
}

/// <summary>
/// Minimal test double for Valheim's <c>MineRock5</c>, used by <see cref="ProceduralRoads.RoadNetworkCommitLog"/>
/// when restoring pre-carve chunk health on live carved rocks.
/// </summary>
public partial class MineRock5 : MonoBehaviour
{
    public class HitArea
    {
        public float m_health = 100f;
    }

    public float m_health = 100f;
    public List<HitArea> m_hitAreas = new();
    public ZNetView? m_nview;
    public int LoadHealthCalls;
    public int UpdateMeshCalls;

    public void LoadHealth()
    {
        LoadHealthCalls++;
    }

    public void UpdateMesh()
    {
        UpdateMeshCalls++;
    }
}
