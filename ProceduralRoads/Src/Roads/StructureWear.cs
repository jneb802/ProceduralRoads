namespace ProceduralRoads;

/// <summary>
/// Whether structures are laid weathered, as a ruin a player can repair: bridges and viaducts with pieces missing and the rest
/// worn as a vanilla location's (<see cref="BridgeLayout.Ruin"/>), staircases worn the same way with railings missing
/// (<see cref="StairWear"/>). When false, structures are laid whole and at full health (a bridge's gap for boats stays open
/// either way). A generation setting (Structures.Weathered): read from the record a structure is planned or built with
/// (<see cref="RoadRules.Weathered"/>), so a network is planned, built and saved with one wear (RoadRules.SerializeWriter);
/// true by default.
/// </summary>
public static class StructureWear
{
    /// <summary>The shipped Structures.Weathered.</summary>
    public const bool DefaultWeathered = true;

    /// <summary>Whether <paramref name="rules"/> lays structures weathered.</summary>
    public static bool Enabled(RoadRules rules) => rules.Weathered;
}
