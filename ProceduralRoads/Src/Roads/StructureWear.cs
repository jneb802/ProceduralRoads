using System;

namespace ProceduralRoads;

/// <summary>The structures that may be laid weathered (the Structures.Weathered setting).</summary>
[Flags]
public enum WeatheredStructures
{
    None = 0,
    Bridges = 1,
    Stairs = 2,
}

/// <summary>
/// Which structures are laid weathered, as a ruin a player can repair: bridges and viaducts with pieces missing and the rest
/// worn as a vanilla location's (<see cref="BridgeLayout.Ruin"/>), staircases worn the same way with railings missing
/// (<see cref="StairWear"/>). One not listed is laid whole and at full health. A generation setting (Structures.Weathered):
/// read from the record a structure is planned or built with (<see cref="RoadRules.Weathered"/>), so a network is planned,
/// built and saved with one wear (RoadRules.SerializeWriter); both by default.
/// </summary>
public static class StructureWear
{
    /// <summary>The shipped Structures.Weathered.</summary>
    public const WeatheredStructures DefaultWeathered = WeatheredStructures.Bridges | WeatheredStructures.Stairs;

    /// <summary>Whether <paramref name="rules"/> lays bridges and viaducts weathered.</summary>
    public static bool Bridges(RoadRules rules) => (rules.Weathered & WeatheredStructures.Bridges) != 0;
    /// <summary>Whether <paramref name="rules"/> lays staircases weathered.</summary>
    public static bool Stairs(RoadRules rules) => (rules.Weathered & WeatheredStructures.Stairs) != 0;
}
