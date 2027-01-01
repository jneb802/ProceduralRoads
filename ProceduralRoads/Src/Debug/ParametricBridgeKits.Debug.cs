using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>What only the developer tools read of the custom kit engine (BridgeKitValidator, the tests).</summary>
internal static partial class ParametricBridgeKits
{
    /// <summary><see cref="SolveOnGround"/>, with the context its kit was solved in (<paramref name="context"/>): what the
    /// validator asks the kit's fit of (<see cref="TryEvaluateKitFit"/>).</summary>
    internal static List<StructurePiece> SolveOnGround(
        RegisteredKit kit,
        RoadCrossing crossing,
        int seed,
        float deckH,
        Heightmap.Biome biome,
        Func<Vector2, float> groundAtWorld,
        Func<int, int, float> vertices,
        BridgeLayout.ShipWay? shipWay,
        bool weathered,
        bool openGap,
        out string? error,
        out BridgeKitContext context,
        Func<string, bool>? prefabExists = null,
        bool runBuriedOmit = true) =>
        SolveOnGroundCore(kit, crossing, seed, deckH, biome, groundAtWorld, vertices, shipWay, weathered, openGap, out error, out context,
            prefabExists, runBuriedOmit, isFreeSpan: false, resolvedNearEnd: null, resolvedFarEnd: null, DvergrViaduct.DefaultMinViaductPier,
            refuseShipBands: false);

    /// <summary>
    /// Returns the 3D ship navigation clearance bands of <see cref="Ships.RiverShip"/> (<c>Ships.RiverShip.Bands</c>)
    /// as a flat <c>float[]</c> of triples <c>[minY, maxY, halfWidth, ...]</c>.
    /// </summary>
    public static float[] GetShipBands()
    {
        Ships.Band[] bands = Ships.RiverShip.Bands;
        var flat = new float[bands.Length * 3];
        for (int i = 0; i < bands.Length; i++)
        {
            Ships.Band b = bands[i];
            int idx = i * 3;
            flat[idx] = b.Bottom;
            flat[idx + 1] = b.Top;
            flat[idx + 2] = b.Width * 0.5f + Ships.PassingMargin + BridgeLayout.FairwayClearance;
        }
        return flat;
    }
}
