using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// Server-side density tier for roadside clutter.
/// </summary>
public enum ClutterDensity
{
    Off = 0,
    Sparse = 1,
    Normal = 2,
    Rich = 3,
}

/// <summary>
/// Opt-in server settings for roadside clutter &amp; props.
/// Immutable value record carried on <see cref="RoadRules"/>. Off by default; never alters road pathfinding,
/// staircases, or crossing geometry.
/// </summary>
public sealed record RoadClutterConfig
{
    /// <summary>Shipped defaults: feature off (<see cref="Enabled"/> = false).</summary>
    public static readonly RoadClutterConfig Default = new();

    /// <summary>Master switch (RoadClutter). Off by default.</summary>
    public bool Enabled { get; init; } = false;

    /// <summary>Rolling density scale applied to open-road clutter budgets when enabled.</summary>
    public ClutterDensity Density { get; init; } = ClutterDensity.Normal;

    /// <summary>Whether over-road arch / gateway rules may spawn (separate server control). Off by default.</summary>
    public bool AllowArches { get; init; } = false;

    /// <summary>
    /// Whether biome-authentic roadside light / lantern / torch / brazier rules may spawn (separate server control). Off by default.
    /// Biome-authentic torches, campfires, bonfires, and braziers use standard Valheim fuel (while Mistlands Dvergr lanterns and wisp torches are fuel-free);
    /// players who want permanently lit roads across all biomes can pair ProceduralRoads with an eternal-fuel mod (e.g. FuelEternal / TorchesEternal).
    /// </summary>
    public bool AllowLights { get; init; } = false;

    /// <summary>Whether roadside and intersection signposts may spawn when clutter is enabled (always blank for players to label with <c>E</c>).</summary>
    public bool AllowSigns { get; init; } = true;

    /// <summary>
    /// Comma-separated list of clutter rule IDs disabled by the server host.
    /// </summary>
    public string DisabledIds { get; init; } = "";

    /// <summary>Effective density taking <see cref="Enabled"/> into account.</summary>
    public ClutterDensity EffectiveDensity => Enabled ? Density : ClutterDensity.Off;

    /// <summary>Whether clutter indexing and placement are active.</summary>
    public bool IsActive => Enabled && Density != ClutterDensity.Off;

    /// <summary>
    /// Spacing multiplier for rolling density budgets (higher = sparser, lower = richer).
    /// Sparse stretches spacing by 1.4x, Normal uses 0.85x, Rich tightens to 0.50x.
    /// </summary>
    public float SpacingScale => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 1.40f,
        ClutterDensity.Normal => 0.85f,
        ClutterDensity.Rich => 0.50f,
        _ => float.PositiveInfinity,
    };

    /// <summary>Open-road rolling vignette window in metres (~160 m at Sparse, ~90 m at Normal, ~45 m at Rich).</summary>
    public float OpenRoadBudgetWindowMeters => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 160f,
        ClutterDensity.Normal => 90f,
        ClutterDensity.Rich => 45f,
        _ => float.PositiveInfinity,
    };

    /// <summary>Minimum along-road spacing between over-road arches in metres (~900 m Sparse, ~550 m Normal, ~320 m Rich).</summary>
    public float ArchSpacingMeters => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 900f,
        ClutterDensity.Normal => 550f,
        ClutterDensity.Rich => 320f,
        _ => float.PositiveInfinity,
    };

    /// <summary>Parses <see cref="DisabledIds"/> into a case-insensitive set of disabled pack or rule IDs.</summary>
    public HashSet<string> ParseDisabledIds()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(DisabledIds)) return set;
        foreach (string raw in DisabledIds.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = raw.Trim();
            if (trimmed.Length > 0) set.Add(trimmed);
        }
        return set;
    }
}
