using HarmonyLib;

namespace ProceduralRoads;

/// <summary>
/// Harmony patch on <see cref="Piece.Awake"/> that keeps procedural RoadClutter pieces out of monster aggro and
/// player-base spawn suppression (docs/OWNERS.md).
/// </summary>
public static class Piece_Patch
{
    [HarmonyPatch(typeof(Piece), nameof(Piece.Awake))]
    public static class Piece_Awake_Patch
    {
        [HarmonyPostfix]
        public static void Postfix(Piece __instance)
        {
            ApplyClutterAggroGuard(__instance);
        }
    }

    /// <summary>
    /// Clears static-target aggro flags (<see cref="StaticTarget.m_primaryTarget"/>,
    /// <see cref="StaticTarget.m_randomTarget"/>, <see cref="Piece.m_targetNonPlayerBuilt"/>) and strips
    /// <see cref="EffectArea.Type.PlayerBase"/> from every child <see cref="EffectArea"/> (including inactive children)
    /// when <paramref name="piece"/> is a non-player-built RoadClutter piece
    /// (<see cref="RoadClutterState.ClutterMarkerHash"/> == 1).
    /// Runs from <see cref="Piece_Awake_Patch.Postfix"/> on zone reloads, ghost-to-live spawns, and clients, and
    /// directly from <see cref="StructurePlacement.SpawnClutterPiece"/> after tagging freshly instantiated live pieces.
    /// </summary>
    internal static void ApplyClutterAggroGuard(Piece? piece)
    {
        if (piece == null)
            return;
        if (piece.m_nview == null || piece.m_nview.GetZDO() is not ZDO zdo)
            return;
        if (!RoadClutterPlacement.ShouldStripClutterMobAggro(zdo, piece.IsPlacedByPlayer()))
            return;

        piece.m_primaryTarget = false;
        piece.m_randomTarget = false;
        piece.m_targetNonPlayerBuilt = false;

        EffectArea[] areas = piece.GetComponentsInChildren<EffectArea>(includeInactive: true);
        for (int i = 0; i < areas.Length; i++)
        {
            EffectArea ea = areas[i];
            if (ea != null && (ea.m_type & EffectArea.Type.PlayerBase) != 0)
                ea.m_type &= ~EffectArea.Type.PlayerBase;
        }
    }
}
