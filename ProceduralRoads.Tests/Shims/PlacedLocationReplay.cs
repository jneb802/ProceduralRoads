// Roads-only stand-in: the replay of a location's prefab (PlacedLocationReader.cs, not compiled here: it reads the game's assets).

using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class PlacedLocationReader
{
    /// <summary>The parts each placed location kept, as a test sets them: the harness has no prefab to replay. A location none were
    /// set for cannot be read, as a prefab that cannot be loaded.</summary>
    internal static readonly Dictionary<Vector2, IReadOnlyList<LevelOp>> ReplayedOps = new();

    /// <summary>The networked parts a location's replay reads from its prefab, as a test sets them: handed to the one part matcher
    /// (LocationPrefabLevelling.SetParts) as the game's draw hands them (LocationPrefabLevelling.PlacedOps).</summary>
    internal static readonly Dictionary<Vector2, (string Prefab, LocationPrefabLevelling.Part[] Parts)> ReplayedParts = new();

    private static partial IReadOnlyList<LevelOp>? Replay(Vector2 centre, ZDO proxy)
    {
        if (!ReplayedOps.TryGetValue(centre, out IReadOnlyList<LevelOp>? ops)) return null;
        if (ReplayedParts.TryGetValue(centre, out var parts)) LocationPrefabLevelling.SetParts(parts.Prefab, parts.Parts);
        return ops;
    }
}
