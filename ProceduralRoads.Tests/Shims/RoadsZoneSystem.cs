// Roads' part of the ZoneSystem double (Valheim.Testing.Doubles): the game's set of generated zones, which the mod
// reads through the publicized assembly, is the double's Generated set; and how far round a player it generates them.
public partial class ZoneSystem
{
    public System.Collections.Generic.HashSet<Vector2s> m_generatedZones => Generated;

    public SimulationDistance m_simulationDistance = new SimulationDistance(2, 2, classic: true);

    public bool ZonesWithinRadius(Vector2s zoneA, Vector2s zoneB, int zoneRadius, bool ghostZone = false)
    {
        float reach = zoneRadius * 64f + (ghostZone ? 64f * 0.8f : 64f * 0.5f);
        float x = (zoneA.x - zoneB.x) * 64f, z = (zoneA.y - zoneB.y) * 64f;
        return x * x + z * z < reach * reach;
    }
}

/// <summary>The game's simulation distance: the zones it simulates near a player and those beyond, over a square of zones
/// (classic) or a circle.</summary>
public struct SimulationDistance
{
    private readonly int near, far;
    public SimulationDistance(int nearSimulationDistance, int farSimulationDistance, bool classic = false)
    { near = nearSimulationDistance; far = farSimulationDistance; IsClassic = classic; }
    public int NearSimulationDistance => near;
    public int TotalSimulationDistance => near + far;
    public bool IsClassic { get; }
}
