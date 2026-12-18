using System;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Room cut for a flight off a viaduct's deck. Where
/// a row of the flight would be refused for lying buried, the ground is shaped round it instead: a terrace cut along the row
/// down to its walk (the row's own cuts, StairLayout.AddCuts, the one owner of stair excavation, committed as every
/// staircase's are) and beside it a battered face rising <see cref="BatterRise"/> a metre out, varied along the contour, with
/// <see cref="BatterRough"/> roughness, out to where it meets the slope; never past the terrain's own cap
/// (RoadConstants.TerrainDeltaMax, 8 m: the earthwork cap every road is held to) anywhere, never further out than
/// <see cref="BatterReach"/>. The search pays for the digging (<see cref="ShapePrice"/>) on top of the burial price, so it
/// prefers the least.
/// </summary>
public static partial class StairLayout
{
    /// <summary>Set on this thread while a flight off a viaduct's deck is laid (RoadStairRuns.DeckFlight,
    /// up or down): its buried rows are shaped in (<see cref="ShapedFace"/>) rather than refused.</summary>
    [ThreadStatic] internal static bool CutFlight;

    /// <summary>A staircase's own top start pad, kept off its own battered faces as a Location's ground is
    /// (<see cref="Face"/>): the road's end disc (RoadEndRing.RoadsEnd round its centre) at the top's height.</summary>
    internal readonly struct KeptPadArea : IEquatable<KeptPadArea>
    {
        public bool Equals(KeptPadArea o) => End == o.End && Disc == o.Disc && Height == o.Height;
        public override bool Equals(object? o) => o is KeptPadArea k && Equals(k);
        public override int GetHashCode() => End.GetHashCode() ^ Disc.GetHashCode() * 397 ^ Height.GetHashCode() * 7919;
        public readonly Vector2 End;
        public readonly float Disc, Height;
        public KeptPadArea(Vector2 end, float disc, float height) => (End, Disc, Height) = (end, disc, height);

        /// <summary>Whether a cut at <paramref name="p"/> to <paramref name="target"/> leaves the disc's nearest point more than a
        /// step under its height (StairLayout.Walkable, as RoadEndRing.PadUnder's DugAway reads it, on the writer's one cut formula,
        /// RoadTerrainModifier.CutHeightAt).</summary>
        public bool Digs(Vector2 p, float target)
        {
            if (target >= Height || Walkable(target, Height)) return false;
            Vector2 d = p - End;
            float maxReach = Disc + RoadTerrainModifier.StairCutReach;
            float sqr = d.sqrMagnitude;
            if (sqr > maxReach * maxReach) return false;
            float m = Mathf.Sqrt(sqr);
            Vector2 q = m <= Disc ? p : End + d * (Disc / m);
            float cut = RoadTerrainModifier.CutHeightAt(p, target, CutRadius, q);
            return cut < Height && !Walkable(cut, Height);
        }

        /// <summary>Whether a row set off from <paramref name="start"/> along <paramref name="dir"/>, <paramref name="half"/> wide
        /// each way, walked from <paramref name="height"/>, digs the pad with its own cuts (StairLayout.AddCuts: its walk less
        /// CutBelowSurface), read on its edges and middle; never a row within a step of the pad (its cuts are held at its walk).</summary>
        public bool RowDigs(Vector2 start, Vector2 dir, Vector2 right, float half, float height, Func<float, float, float> ground)
        {
            if (Walkable(height, Height) || height > Height) return false;
            float bound = Disc + RoadTerrainModifier.StairCutReach + PieceRun + half;
            if ((start - End).sqrMagnitude > bound * bound) return false;
            float target = height - CutBelowSurface;
            for (int a = 0; a <= 2; a++)
                for (int s = -1; s <= 1; s++)
                {
                    // Cut only where the ground stands over it (AddCuts).
                    Vector2 p = start + dir * (PieceRun * a / 2f) + right * (half * s);
                    if (ground(p.x, p.y) > target && Digs(p, target)) return true;
                }
            return false;
        }
    }

    /// <summary>A shaped row is a trench where the ground stands over its walk by more than the
    /// staircase's cover (<paramref name="cover"/>, StairCover.RoadStaircase) on BOTH its edges (FitSides); a cut keeps one edge
    /// within the cover. Any heading, any grade. The one judge of a stair trench cut.</summary>
    internal static bool Trench(float left, float right, float cover) => Mathf.Min(left, right) > cover;

    /// <summary>The top pad kept off the faces of the layout searched on this thread (RoadStairRuns.Lay), null for none.</summary>
    [ThreadStatic] internal static KeptPadArea? KeptPad;

    /// <summary>The battered face rises by its biome's rise a metre out from the terrace's edge (<see cref="BatterRiseAt"/>:
    /// RoadRules.BatterRise, about 56 degrees, or steeper where staircases hug the slope), varied by
    /// <see cref="BatterVary"/> along the contour (45 to 63 degrees): rock, not a wall and not a ramp.</summary>
    public const float BatterVary = 0.5f;

#if ROADS_TESTS
    /// <summary>Tests: the biome a staircase's face is read in, in place of the world's (null: the generation's world).</summary>
    [ThreadStatic] internal static Func<float, float, Heightmap.Biome>? BiomeForTests;
#endif

    /// <summary>The battered face's rise at <paramref name="p"/>: its biome's (RoadRules.BatterRiseIn).</summary>
    internal static float BatterRiseAt(Vector2 p) => RoadRules.BatterRiseIn(BiomeAt(p));

    /// <summary>The face's roughness: each cut point's height moves up to this much either way, faded in over its first metre.</summary>
    public const float BatterRough = 0.4f;
    /// <summary>The face reaches at most this far out from the terrace's edge; one that has not met the slope by then is refused.</summary>
    public const float BatterReach = 12f;
    /// <summary>Cut points along and out across the face stand this far apart (the cut radius covers between them).</summary>
    public const float BatterStep = 0.5f;
    /// <summary>Pricing: per square metre of the terrace's depth under the ground (a deep terrace costs much more than a shallow
    /// one), and per metre of the face's tallest cut.</summary>
    public const float ShapeWeight = 2f, ShapeFaceWeight = 1f;

    internal static float ShapePrice(float buried, float face) => ShapeWeight * buried * buried + ShapeFaceWeight * face;

    /// <summary>The tallest cut of the battered face a shaped row needs, or -1 where it may not be shaped: its terrace deeper than
    /// the cap, a face that does not meet the slope within <see cref="BatterReach"/>, or any cut past the cap
    /// (<see cref="RoadRules.ShapedLimit"/>).</summary>
    internal static float ShapedFace(Vector2 start, Vector2 dir, Vector2 right, float width, float baseHeight, float rise,
        Func<float, float, float> ground, float buried, float? shapedLimit = null)
    {
        float cap = shapedLimit ?? RoadRules.OfNetwork.ShapedLimit;
        if (buried + CutBelowSurface > cap) { System.Threading.Interlocked.Increment(ref ShapedTerraceCapped); return -1f; }
        if (!FaceWorst(start, dir, right, width, baseHeight, rise, ground, cap, out bool met, out float worst))
        {
            if (!met) System.Threading.Interlocked.Increment(ref ShapedNeverMet);
            else System.Threading.Interlocked.Increment(ref ShapedFaceCapped);
            return -1f;
        }
        return worst;
    }

    /// <summary>The battered face's cut points beside a shaped row, into the plan's cuts (the terrace is the row's own cuts).</summary>
    internal static void AddShape(StairPlan plan, Vector2 start, float heading, float baseHeight, float rise, float width, Func<float, float, float> ground)
    {
        plan.ShapedRows++;
        Face(start, Forward(heading), Right(heading), width, baseHeight, rise, ground, (p, target, g) =>
        {
            plan.Cuts.Add(new Vector3(p.x, target, p.y));
            plan.MaxCut = Mathf.Max(plan.MaxCut, g - target);
        }, null);
    }

    /// <summary>The tallest cut of the battered face round a turn's wedge (each of its fillers as the kit lays them,
    /// StairFiller.Around, level with the piece before, its face walked out from its long sides), or -1 where it does not meet the
    /// slope within <see cref="BatterReach"/> or cuts past the cap.</summary>
    internal static float WedgeFace(Vector2 pivot, float from, float height, int turn, float width, bool offFloor, FillerKind[]? fillers,
        Func<float, float, float> ground, float? shapedLimit = null) =>
        WedgeFace(pivot, height, StairFiller.Around(from, turn, width, offFloor, fillers), ground, shapedLimit);

    /// <summary><see cref="WedgeFace(Vector2, float, float, int, float, bool, FillerKind[]?, Func{float, float, float}, float?)"/> with <paramref name="around"/> already resolved.</summary>
    internal static float WedgeFace(Vector2 pivot, float height, FillerPiece[] around, Func<float, float, float> ground, float? shapedLimit = null)
    {
        float cap = shapedLimit ?? RoadRules.OfNetwork.ShapedLimit;
        float worst = 0f;
        for (int i = 0; i < around.Length; i++)
        {
            FillerPiece f = StairFiller.At(around[i], pivot);
            if (!FaceWorst(f.Back, Forward(f.Heading), Right(f.Heading), f.Across, height, 0f, ground, cap, out bool met, out float partWorst, f.Depth))
            {
                if (!met) System.Threading.Interlocked.Increment(ref WedgeNeverMet);
                else System.Threading.Interlocked.Increment(ref WedgeFaceCapped);
                return -1f;
            }
            if (partWorst > worst) worst = partWorst;
        }
        return worst;
    }

    /// <summary>The battered face round a turn's wedge, into the plan's cuts (its fillers' own cuts are the terrace).</summary>
    internal static void AddWedgeShape(StairPlan plan, Vector2 pivot, float from, float height, int turn, float width, bool offFloor, StairKit kit,
        Func<float, float, float> ground)
    {
        plan.ShapedWedges++;
        foreach (FillerPiece f in StairFiller.Choose(pivot, from, turn, width, offFloor, kit.Fillers))
            Face(f.Back, Forward(f.Heading), Right(f.Heading), f.Across, height, 0f, ground, (p, target, g) =>
            {
                plan.Cuts.Add(new Vector3(p.x, target, p.y));
                plan.MaxCut = Mathf.Max(plan.MaxCut, g - target);
            }, null, f.Depth);
    }

    /// <summary>Reads the tallest cut of <see cref="Face"/> without allocating callbacks, stopping on the first ray that fails
    /// to meet the slope within <see cref="BatterReach"/> or any point deeper than <paramref name="cap"/>. Uses exact lattice
    /// bounds (<see cref="RoadStairRuns.HighestOver"/>) and <see cref="BatterTarget"/> noise bounds to skip sides that clear on
    /// their first step and avoid noise reads where the bound already decides a step.</summary>
    private static readonly float[] s_rowAlongOrder = { BatterStep * 0.5f, BatterStep * 3.5f, BatterStep * 1.5f, BatterStep * 2.5f };

    private static bool FaceWorst(Vector2 start, Vector2 dir, Vector2 right, float width, float baseHeight, float rise, Func<float, float, float> ground,
        float cap, out bool met, out float worst, float length = PieceRun)
    {
        float batter = BatterRiseAt(start);
        Func<Vector2, float, bool>? keepOut = t_hugApproach;
        KeptPadArea? pad = KeptPad;
        bool hasPad = pad.HasValue;
        KeptPadArea kept = pad.GetValueOrDefault();
        bool noStops = keepOut == null && !hasPad;
        worst = 0f;
        met = true;
        float firstAlong = BatterStep / 2f;
        if (firstAlong >= length) return true;
        bool standardRow = length == PieceRun;
        float lastAlong = firstAlong;
        if (standardRow) lastAlong = s_rowAlongOrder[1];
        else for (float next = firstAlong + BatterStep; next < length; next += BatterStep) lastAlong = next;
        float minFloor = baseHeight + (rise < 0f ? rise * lastAlong / length : rise * firstAlong / length) - CutBelowSurface;
        float minSlope = batter - BatterVary, maxSlope = batter + BatterVary;
        float firstRough = BatterRough * Mathf.Clamp01(BatterStep);
        float minTargetFirst = minFloor + BatterStep * minSlope - firstRough;
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        const float boxPad = 0.01f, roundMargin = 0.001f;
        for (int side = -1; side <= 1; side += 2)
        {
            // Exact per-side first-step bound: if the highest terrain anywhere on the d = BatterStep line segment lies at or
            // below the lowest possible BatterTarget there, every ray on this side meets the slope on its very first step.
            Vector2 sideOff = right * (side * (width * 0.5f + BatterStep));
            Vector2 segA = start + dir * firstAlong + sideOff;
            Vector2 segB = start + dir * lastAlong + sideOff;
            float minX = (segA.x < segB.x ? segA.x : segB.x) - boxPad;
            float maxX = (segA.x > segB.x ? segA.x : segB.x) + boxPad;
            float minZ = (segA.y < segB.y ? segA.y : segB.y) - boxPad;
            float maxZ = (segA.y > segB.y ? segA.y : segB.y) + boxPad;
            float hiFirst = lattice != null
                ? RoadStairRuns.HighestOver(scratch!, lattice.World, minX, maxX, minZ, maxZ)
                : RoadStairRuns.HighestOver(ground, minX, maxX, minZ, maxZ);
            if (hiFirst + roundMargin <= minTargetFirst) continue;
            Vector2 sideEdge = right * (side * (width * 0.5f));
            Vector2 sideStep = right * side;
            // On standard PieceRun rows, probe the two piece ends (0.25, 1.75) before the interior stations (0.75, 1.25):
            // max() is order-independent on passes and checking both ends first rejects cliff failures in half the rays.
            int count = standardRow ? s_rowAlongOrder.Length : 0;
            for (int idx = 0; standardRow ? idx < count : firstAlong + idx * BatterStep < length; idx++)
            {
                float along = standardRow ? s_rowAlongOrder[idx] : firstAlong + idx * BatterStep;
                float floor = baseHeight + rise * along / length - CutBelowSurface;
                Vector2 edge = start + dir * along + sideEdge;
                bool rayMet = false;
                for (float d = BatterStep; d <= BatterReach + 1e-3f; d += BatterStep)
                {
                    Vector2 p = edge + sideStep * d;
                    float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                    float roughMax = d < 1f ? BatterRough * d : BatterRough;
                    float targetMin = floor + d * minSlope - roughMax;
                    if (g <= targetMin - roundMargin) { rayMet = true; break; }
                    if (noStops)
                    {
                        float targetMax = floor + d * maxSlope + roughMax;
                        if (g > targetMax + cap + roundMargin) { worst = g - targetMax; return false; }
                    }
                    float target = BatterTarget(p, floor, d, batter);
                    if (g <= target) { rayMet = true; break; }
                    if (keepOut != null && keepOut(p, target)) break;
                    if (hasPad && kept.Digs(p, target)) break;
                    float cutDepth = g - target;
                    if (cutDepth > worst)
                    {
                        worst = cutDepth;
                        if (worst > cap) return false;
                    }
                }
                if (!rayMet) { met = false; return false; }
            }
        }
        return true;
    }

    /// <summary>Walks the face out from both of a row's long edges, every half metre along it, calling <paramref name="cut"/> for
    /// each point where the ground stands over the face, until the face meets the ground; <paramref name="never"/> where it does
    /// not within <see cref="BatterReach"/>.</summary>
    private static void Face(Vector2 start, Vector2 dir, Vector2 right, float width, float baseHeight, float rise, Func<float, float, float> ground,
        Action<Vector2, float, float> cut, Action? never, float length = PieceRun)
    {
        float batter = BatterRiseAt(start);
        Func<Vector2, float, bool>? keepOut = t_hugApproach;
        KeptPadArea? pad = KeptPad;
        for (float along = BatterStep / 2f; along < length; along += BatterStep)
        {
            float floor = baseHeight + rise * along / length - CutBelowSurface;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 edge = start + dir * along + right * (side * width / 2f);
                bool met = false;
                for (float d = BatterStep; d <= BatterReach + 1e-3f; d += BatterStep)
                {
                    Vector2 p = edge + right * (side * d);
                    float target = BatterTarget(p, floor, d, batter), g = ground(p.x, p.y);
                    if (g <= target) { met = true; break; }
                    // Never a cut in a footprint (the writer leaves its ground to its location): not shaped there.
                    if (keepOut != null && keepOut(p, target)) break;
                    // Nor where the cut would dig its own top's start pad away (KeptPad).
                    if (pad is KeptPadArea kept && kept.Digs(p, target)) break;
                    cut(p, target, g);
                }
                if (!met) never?.Invoke();
            }
        }
    }

    /// <summary>The face's height <paramref name="d"/> metres out from the terrace: the floor, the batter's rise (its slope varied
    /// by slow noise along the contour), and fine roughness.</summary>
    internal static float BatterTarget(Vector2 p, float floor, float d, float batter = RoadRules.BatterRise)
    {
        float slope = batter + BatterVary * Signed(ValueNoise(p.x / 6f, p.y / 6f, 17));
        float rough = BatterRough * Signed(ValueNoise(p.x / 1.5f, p.y / 1.5f, 91)) * Mathf.Clamp01(d);
        return floor + d * slope + rough;
    }

    /// <summary>A value in [0, 1] mapped onto [-1, 1].</summary>
    private static float Signed(float v) => 2f * v - 1f;

    /// <summary>Smooth value noise in [0, 1] (deterministic, no engine call).</summary>
    private static float ValueNoise(float x, float z, int salt)
    {
        int x0 = Mathf.FloorToInt(x), z0 = Mathf.FloorToInt(z);
        float fx = x - x0, fz = z - z0;
        fx = fx * fx * (3f - 2f * fx); fz = fz * fz * (3f - 2f * fz);
        return Mathf.Lerp(Mathf.Lerp(NoiseHash(x0, z0, salt), NoiseHash(x0 + 1, z0, salt), fx),
            Mathf.Lerp(NoiseHash(x0, z0 + 1, salt), NoiseHash(x0 + 1, z0 + 1, salt), fx), fz);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static float NoiseHash(int i, int k, int salt)
    {
        unchecked
        {
            uint h = (uint)(i * 374761393 + k * 668265263 + salt * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
        }
    }
}
