namespace ProceduralRoads;


/// <summary>
/// Policy for crossings that are the only road link to a port location.
/// </summary>
public enum BridgeJobPortLinkPolicy
{
    /// <summary>Give crossings that are the only link to a port the tier-1 priority bonus.</summary>
    Prefer = 0,
    /// <summary>Default: neither bonus nor exclusion for port-only links (required-location bonus unchanged).</summary>
    Allow = 1,
    /// <summary>Exclude crossings that are the only link to a port from bridge job selection so wagon travel to ports stays open.</summary>
    Never = 2,
}

/// <summary>
/// Generation settings for the opt-in "Bridges to Be Built" system.
/// Immutable value record carried on <see cref="RoadRules"/>, snapshotted when a network is generated and saved with its
/// bridge jobs (<see cref="BridgeJobRegistry.Serialize"/>), so later config edits never strip or restore bridges in an existing
/// world; a run that adds islands to the network (road_regen_islands) selects with the network's (<see cref="RoadRules.WithTheNetworksWear"/>).
/// </summary>
public sealed record BridgeJobConfig
{
    /// <summary>Shipped defaults: feature off (<see cref="Enabled"/> = false).</summary>
    public static readonly BridgeJobConfig Default = new();

    /// <summary>Master switch (BridgeJobs). Off by default.</summary>
    public bool Enabled { get; init; } = false;

    /// <summary>Target fraction [0, 1] of eligible crossings per island selected as bridge jobs.</summary>
    public float TargetShare { get; init; } = 0.25f;

    /// <summary>Maximum number of bridge jobs chosen on any single island.</summary>
    public int MaxPerIsland { get; init; } = 2;

    /// <summary>Minimum spacing in metres between selected bridge jobs on the same island (never cross-island).</summary>
    public float MinSpacingMeters { get; init; } = 400f;

    /// <summary>Minimum crossing span (bank to bank, metres) eligible for a bridge job.</summary>
    public float MinSpanMeters { get; init; } = 24f;

    /// <summary>Maximum crossing span (bank to bank, metres) eligible for a bridge job (0 = unlimited).</summary>
    public float MaxSpanMeters { get; init; } = 0f;

    /// <summary>Maximum number of bridge jobs on the starter island (0 keeps the starter island fully bridged).</summary>
    public int StarterIslandCap { get; init; } = 1;

    /// <summary>When true, an uncompleted job's ruin keeps grounded bank abutments/piers/footings so the site reads as a collapsed bridge.</summary>
    public bool LeaveAbutments { get; init; } = true;

    /// <summary>Whether Dvergr viaducts may be selected as bridge jobs (false by default: tall multi-pier spans).</summary>
    public bool AllowViaducts { get; init; } = false;

    /// <summary>Whether shallow standing-pool ford spans may be selected as bridge jobs (false by default).</summary>
    public bool IncludeShallowPools { get; init; } = false;


    /// <summary>Policy for crossings that are the only road link to a port (Allow by default).</summary>
    public BridgeJobPortLinkPolicy CutPortLinks { get; init; } = BridgeJobPortLinkPolicy.Allow;

    /// <summary>Default of the live server switch BridgeJobsAutoComplete (<c>ProceduralRoadsPlugin.BridgeJobsAutoCompleteEnabled</c>):
    /// automatically complete open bridge jobs once player pieces pass evaluation (a claimed job is its claimer's to complete).
    /// Read from the .cfg on every check and never saved with the network, so it is not a member of this record.</summary>
    public const bool AutoCompleteDefault = true;
}
