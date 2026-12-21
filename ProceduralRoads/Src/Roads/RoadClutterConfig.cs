using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// Server-side density tier for roadside clutter (RoadClutter plan §4, §6).
/// </summary>
public enum ClutterDensity
{
    Off = 0,
    Sparse = 1,
    Normal = 2,
    Rich = 3,
}

/// <summary>
/// Opt-in server settings for roadside clutter &amp; props (RoadClutter plan §1, §4, §6).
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

    /// <summary>Whether over-road arch / gateway rules may spawn (separate server control, plan §6.3). Off by default.</summary>
    public bool AllowArches { get; init; } = false;

    /// <summary>Whether light / lantern / torch / mistlight rules may spawn (separate server control, plan §6.3). Off by default.</summary>
    public bool AllowLights { get; init; } = false;

    /// <summary>Whether directional intersection signposts may spawn when clutter is enabled.</summary>
    public bool AllowSigns { get; init; } = true;

    /// <summary>Whether the built-in vanilla scenery pack is active when clutter is enabled.</summary>
    public bool UseBuiltInVanillaPack { get; init; } = true;

    /// <summary>
    /// Comma-separated list of pack GUIDs or rule IDs disabled by the server host without editing mod packs
    /// (plan §6.1, §7).
    /// </summary>
    public string DisabledIds { get; init; } = "";

    /// <summary>Effective density taking <see cref="Enabled"/> into account.</summary>
    public ClutterDensity EffectiveDensity => Enabled ? Density : ClutterDensity.Off;

    /// <summary>Whether clutter indexing and placement are active.</summary>
    public bool IsActive => Enabled && Density != ClutterDensity.Off;

    /// <summary>
    /// Spacing multiplier for rolling density budgets (higher = sparser, lower = richer).
    /// Sparse stretches spacing by 1.5x, Normal is 1.0x, Rich tightens to 0.7x.
    /// </summary>
    public float SpacingScale => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 1.5f,
        ClutterDensity.Normal => 1.0f,
        ClutterDensity.Rich => 0.7f,
        _ => float.PositiveInfinity,
    };

    /// <summary>Open-road rolling vignette window in metres (plan §4.1: max 1 vignette per ~250-350 m at Normal).</summary>
    public float OpenRoadBudgetWindowMeters => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 420f,
        ClutterDensity.Normal => 280f,
        ClutterDensity.Rich => 180f,
        _ => float.PositiveInfinity,
    };

    /// <summary>Minimum along-road spacing between over-road arches in metres (plan §3.3, §4.1: max 1 per 800 m at Normal).</summary>
    public float ArchSpacingMeters => EffectiveDensity switch
    {
        ClutterDensity.Sparse => 1200f,
        ClutterDensity.Normal => 800f,
        ClutterDensity.Rich => 550f,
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
