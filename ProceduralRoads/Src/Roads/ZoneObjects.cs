using System;

namespace ProceduralRoads;

/// <summary>How much of a zone stands in the game now, for what is looked at there once and remembered (<see cref="RouteGround"/>). Pure.</summary>
internal static class ZoneObjects
{
    internal const int None = 0, Terrain = 1, All = 2;

    /// <summary>How much of a zone that was so much is there: <see cref="All"/>, what stands in it and beside it, only while the game keeps the objects there (<paramref name="kept"/>, <see cref="Kept"/>).
    /// It takes them away at once as the player goes, and the zone itself some seconds later. Whether they are all there (<paramref name="ready"/>) is asked until they are.</summary>
    internal static int There(int was, bool loaded, bool kept, Func<bool> ready) =>
        !loaded ? None : kept && (was == All || ready()) ? All : Terrain;

    /// <summary>Whether the game keeps the objects of <paramref name="zone"/> and of all eight about it while the player is in the zone <paramref name="player"/>, as it chooses them (ZDOMan.FindSectorObjects).</summary>
    internal static bool Kept(Vector2s player, Vector2s zone, SimulationDistance distance, ZoneSystem game)
    {
        int near = distance.NearSimulationDistance;
        for (int x = zone.x - 1; x <= zone.x + 1; x++)
            for (int y = zone.y - 1; y <= zone.y + 1; y++)
                if (Math.Abs(x - player.x) > near || Math.Abs(y - player.y) > near || !(distance.IsClassic || game.ZonesWithinRadius(player, new Vector2s(x, y), near))) return false;
        return true;
    }
}
