using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one owner of the vines our structures hang (docs/OWNERS.md, ornaments): vanilla's hanging vine as a piece, where one hangs
/// on a stone face (a corbel's slope, <see cref="OnCorbel"/>; a wall's or a shaft's upright face, <see cref="OnFace"/>), whether
/// a curtain is there (<see cref="Curtain"/>), whether a vine is clear of the ground (<see cref="Clears"/>), whether it touches
/// the stone it hangs on (<see cref="Touches"/>), and its leaves (<see cref="Leaves"/>). Every vine piece is made here
/// (<see cref="Hang"/>). Each caller keeps its own pattern (the viaduct's piers, a staircase's supports) and its own values
/// where they differ (the ground clearance: <see cref="ViaductGroundClear"/>, <see cref="StairGroundClear"/>); a vine is
/// dressing: rolled from the caller's keyed rolls, hung after the support rule has read the structure, never read by it.
/// Hung today by the Dvergr viaduct (<see cref="DvergrViaduct"/>), black marble staircases (<see cref="StairSupport"/>: its
/// cornice columns and its walls) and roadside clutter (<see cref="RoadClutterCatalog"/>'s vine pieces and the planner's flush
/// ornament, <see cref="RoadClutterPlanner"/>); stone staircases and the other bridge kits hang none (<see cref="StairKit.Vines"/>).
/// </summary>
internal static class Vines
{
    /// <summary>Vanilla's hanging vine: networked, WearNTear 20 / Wood, no support of its own to give; its box 1 x 1 x 0.3
    /// about its origin, its leaves 2.3 x 2.4 m on its local -z side. Hung with its origin on a stone face, local +z into the
    /// stone, as vanilla's are, so its box reaches into the stone it hangs from.</summary>
    public const string Prefab = "vines";

    /// <summary>Whether <paramref name="prefab"/> names the vine: how a caller that holds a piece by its prefab (roadside
    /// clutter) tells a vine it hung from the stone it hangs on.</summary>
    public static bool Is(string prefab) => string.Equals(prefab, Prefab, System.StringComparison.Ordinal);

    /// <summary>A curtain is there at the vanilla viaduct's 40 % (Mistlands_Viaduct1 GameObject/pillar/vines .. vines (7),
    /// RandomSpawn 40 each; Mistlands_Viaduct2's the same): each of a pier's eight, and each of a staircase's.</summary>
    public const float CurtainChance = 0.4f;

    /// <summary>The viaduct's: a vine is hung only where its origin stands this far over the ground, its leaves reaching
    /// <see cref="Below"/> under it, so none is in the ground.</summary>
    public const float ViaductGroundClear = 1.2f;

    /// <summary>A staircase's: a vine is hung where its origin is at or over the finished ground; its leaves may reach down to
    /// the ground and lie on it, as vanilla's Mistlands Dvergr structures drape theirs to the grass at the foot of the stone.</summary>
    public const float StairGroundClear = 0f;

    /// <summary>A vine is hung only within this of a stone piece the structure has (its origin inside the piece's bounds grown
    /// by this): never in the air where a ruined or dropped piece was. A vine with no piece under its box would wear away
    /// (vines' WearNTear m_noSupportWear).</summary>
    public const float Touch = 0.2f;

    /// <summary>The leaves about the origin (the meshes): 2.3 m across their local x (<see cref="HalfAcross"/> each way), from
    /// <see cref="Below"/> under to <see cref="Above"/> over on their local y, on the face of their box (local z -<see cref="Front"/>).</summary>
    public const float HalfAcross = 1.15f, Below = 1.17f, Above = 1.26f, Front = 0.15f;

    /// <summary>Vanilla's corbel vine (<see cref="OnCorbel"/>): out from the corbel's middle, up, and pitched; the one owner of
    /// those offsets, which the viaduct's pier pattern's matching slope vines are written from.</summary>
    public const float CorbelOut = 0.55f, CorbelUp = 0.04f, CorbelPitch = -26f;

    /// <summary>The vine's rolls as vanilla hangs them: hanging (its leaves down from its origin), sideways, upright.</summary>
    public const float Hanging = 180f;

    /// <summary>Whether a curtain is there: its <paramref name="roll"/> (the caller's keyed roll, in [0, 1)) under
    /// <paramref name="chance"/>.</summary>
    public static bool Curtain(float roll, float chance = CurtainChance) => roll < chance;

    /// <summary>Whether a vine's origin at height <paramref name="y"/> stands <paramref name="clear"/> or more over the ground
    /// under it (<paramref name="ground"/>); ground not known (NaN): none hung.</summary>
    public static bool Clears(float y, float ground, float clear) => !float.IsNaN(ground) && !(y < ground + clear);

    /// <summary>Whether a vine's origin lies within <see cref="Touch"/> of a stone piece's bounds, read on the piece's own axes:
    /// the origin's offset from the bounds' middle (<paramref name="du"/>, <paramref name="dv"/>, <paramref name="dy"/>) against
    /// its half-extents.</summary>
    public static bool Touches(float du, float dv, float dy, float hu, float hv, float hy) =>
        FloatBits.Abs(du) <= hu + Touch && FloatBits.Abs(dv) <= hv + Touch && FloatBits.Abs(dy) <= hy + Touch;

    /// <summary>Whether a vine touches <paramref name="stone"/> (<see cref="Touches(float, float, float, float, float, float)"/>),
    /// a piece turned by its yaw alone, its bounds the measured ones (<see cref="BuriedPieces.BoundsOf"/>).</summary>
    public static bool Touches(StructurePiece vine, StructurePiece stone)
    {
        if (!BuriedPieces.BoundsOf(stone.Prefab, out Vector3 min, out Vector3 max)) return false;
        Vector3 d = vine.Position - stone.Position;
        var flat = new Vector2(d.x, d.z);
        float x = Vector2.Dot(flat, StairLayout.Right(stone.YawDegrees)), z = Vector2.Dot(flat, StairLayout.Forward(stone.YawDegrees));
        return Touches(x - (min.x + max.x) / 2f, z - (min.z + max.z) / 2f, d.y - (min.y + max.y) / 2f,
            (max.x - min.x) / 2f, (max.z - min.z) / 2f, (max.y - min.y) / 2f);
    }

    /// <summary>A vine: its origin, its turn (pitch, yaw, roll). The one place a vine piece is made.</summary>
    public static StructurePiece Hang(Vector3 origin, float pitch, float yaw, float roll) => new()
    {
        Kind = StructurePieceKind.Flair, Prefab = Prefab, Position = origin, PitchDegrees = pitch, YawDegrees = yaw, RollDegrees = roll,
    };

    /// <summary>
    /// The vine vanilla's viaduct hangs on a corbel's sloped face (the viaduct's pier pattern's pitched vines and the corbels'
    /// own of curtains 4 to 7: on the blackmarble_out_1 at (5, -0.5, -3) turned 270, the vine at (5.55, -0.35, -2.96) turned
    /// 180, pitched 26 degrees): its origin <see cref="CorbelOut"/> out from the corbel's middle along its overhang (the
    /// corbel's local +x) and <see cref="CorbelUp"/> up, on the slope; pitched to it, hanging, turned the corbel's yaw less 90
    /// so its local +z goes into the stone. The one place a vine is hung on any corbel the viaduct's pattern does not list (a
    /// staircase's cornice columns).
    /// </summary>
    public static StructurePiece OnCorbel(StructurePiece corbel)
    {
        Vector2 outward = StairLayout.Right(corbel.YawDegrees);
        return Hang(corbel.Position + new Vector3(outward.x * CorbelOut, CorbelUp, outward.y * CorbelOut),
            CorbelPitch, StairLayout.Wrap(corbel.YawDegrees - 90f), Hanging);
    }

    /// <summary>A vine hanging on an upright stone face (a wall's, a shaft's): its origin on the face at <paramref name="at"/>,
    /// <paramref name="y"/>, level, hanging, its local +z into the stone, which lies toward <paramref name="intoYaw"/> (the
    /// heading from the face into it).</summary>
    public static StructurePiece OnFace(Vector2 at, float y, float intoYaw) =>
        Hang(new Vector3(at.x, y, at.y), 0f, StairLayout.Wrap(intoYaw), Hanging);

    /// <summary>Points over a vine's leaves (a 5 x 5 grid over their face, <see cref="HalfAcross"/>, <see cref="Below"/>,
    /// <see cref="Above"/>, <see cref="Front"/>), in the world: what a caller reads where the leaves must not reach (the
    /// headroom over a walk).</summary>
    public static IEnumerable<Vector3> Leaves(StructurePiece vine)
    {
        Quaternion turn = StructurePlacement.Rotation(vine);
        for (int i = 0; i <= 4; i++)
            for (int j = 0; j <= 4; j++)
                yield return vine.Position + turn * new Vector3(Mathf.Lerp(-HalfAcross, HalfAcross, i / 4f), Mathf.Lerp(-Below, Above, j / 4f), -Front);
    }
}
