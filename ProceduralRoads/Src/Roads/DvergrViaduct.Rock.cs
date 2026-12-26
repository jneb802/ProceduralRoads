using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Pier rocks: a Mistlands rock under a viaduct's
/// pier where the pier is at its limit, as the vanilla viaduct stands every pier on one. Only a top-up: a viaduct the support
/// rule holds whole, its deck and every railing, gets none; one it does not gets a rock under each pier at fault, smallest
/// scale first, until it holds, where the pier's biome allows one (RoadRules.PierRock). No scale that holds it: no rock at all,
/// and the viaduct is refused or built without one.
/// </summary>
public static partial class DvergrViaduct
{
    /// <summary>How the vanilla viaduct nests a pier's rock (Mistlands_Viaduct1, at scale 0.5): its root a quarter of a metre
    /// along the deck and a quarter across (toward the deck's left, <c>side</c>) from the centre of the pier's footing cross,
    /// turned a quarter turn off the deck's heading. Kept here per unit of scale (0.5 m at scale 1), so the pier stands on the
    /// same place of the rock at every scale.</summary>
    public const float RockNestAlong = 0.5f, RockNestAcross = 0.5f, RockTurn = 90f;

    /// <summary>How far a pier's footings sink under the lowest point of the rock under them, at most: a footing ends on the
    /// 2 m grid of the pier's blocks over it (its 8 m less one block), so it reaches that point and goes no further than a
    /// block into the rock (vanilla's sink 0 to 2.24 m).</summary>
    private static float FootingOverRock => 2f * Extents(Footing).y - Module;

    /// <summary>How far apart a rock's top is read under what stands on it: a pier's footing cross (<see cref="PierRockOf"/>) and a
    /// staircase's walk (StairKeepOut).</summary>
    internal const float RockReadStep = 0.25f;

    /// <summary>How far from its root across the ground a rock at <paramref name="scale"/> may reach: its collider bounds'
    /// farthest corner (BuriedPieces.PierRockMin, PierRockMax). The reach kept off a Location, and the reach a walk is read in.</summary>
    internal static float ReachAt(float scale) => scale * Mathf.Max(BuriedPieces.PierRockMax.magnitude, BuriedPieces.PierRockMin.magnitude,
        new Vector2(BuriedPieces.PierRockMin.x, BuriedPieces.PierRockMax.y).magnitude, new Vector2(BuriedPieces.PierRockMax.x, BuriedPieces.PierRockMin.y).magnitude);

    /// <summary>One pier's rock as laid: its root, its turn, its scale and the lowest point of the rock (or the finished ground,
    /// where higher) under the pier's footing cross, where the footings end.</summary>
    public readonly struct PierRock
    {
        public readonly int Pier;
        public readonly Vector3 Root;
        public readonly float Yaw, Scale, Low;
        public PierRock(int pier, Vector3 root, float yaw, float scale, float low) { Pier = pier; Root = root; Yaw = yaw; Scale = scale; Low = low; }

        /// <summary>The rock's top over (<paramref name="x"/>, <paramref name="z"/>) of the world (BuriedPieces.PierRockTop, its
        /// own frame scaled about its root), NaN off it.</summary>
        public float Top(float x, float z)
        {
            var d = new Vector2(x - Root.x, z - Root.z);
            float lx = Vector2.Dot(d, StairLayout.Right(Yaw)), lz = Vector2.Dot(d, StairLayout.Forward(Yaw));
            return Root.y + Scale * BuriedPieces.PierRockTop(lx / Scale, lz / Scale);
        }

        /// <summary>How far from its root across the ground the rock may reach at its scale (<see cref="ReachAt"/>).</summary>
        public float Reach => ReachAt(Scale);

        /// <summary>The piece it is laid as (<see cref="StructurePieceKind.ViaductRock"/>, saved with its scale).</summary>
        public StructurePiece Piece() => new()
        {
            Kind = StructurePieceKind.ViaductRock, Prefab = BuriedPieces.PierRockPrefab, Position = Root, YawDegrees = Yaw, Scale = Scale,
        };
    }

    /// <summary>
    /// The virtual pier of the pier standing on <paramref name="rock"/>,
    /// the pier continued down through its rock to the ground: each of its shafts' footings (<see cref="Shafts"/>, laid as
    /// <see cref="Lay"/> lays them round the pier's centre, the rock's root less its nesting, <see cref="RockNestAlong"/>), by
    /// its footprint, from the ground the rock's root stands on (<see cref="PierRock.Root"/>, the lowest finished ground under
    /// the shafts: <paramref name="low"/>) up to the rock's lowest point under them (<see cref="PierRock.Low"/>, where the
    /// footings end, a block into the rock at most: <paramref name="high"/>). A walk keeps out of it as out of the pier itself
    /// (StairKeepOut.Built); the rock outside it is no body, and the rock pass carves what of it a walk or a road meets
    /// (RoadRockHit.Judged), the rock under the pier left standing.
    /// </summary>
    internal static List<StructurePiece> VirtualPier(RoadCrossing crossing, PierRock rock, out float low, out float high)
    {
        Vector2 dir = crossing.Direction, side = new(-dir.y, dir.x);
        float along = crossing.Along(new Vector2(rock.Root.x, rock.Root.z)) - RockNestAlong * rock.Scale;
        float yaw = BridgeLayout.YawDegrees(dir);
        low = rock.Root.y;
        high = rock.Low;
        var footings = new List<StructurePiece>();
        foreach (var (du, v, footingTurn) in Shafts)
        {
            Vector2 p = crossing.FromBank + dir * (along + du) + side * v;
            footings.Add(new StructurePiece
            {
                Kind = StructurePieceKind.ViaductPier, Prefab = Footing, Position = new Vector3(p.x, rock.Low, p.y), YawDegrees = StairLayout.Wrap(yaw + footingTurn),
            });
        }
        return footings;
    }

    /// <summary>A viaduct's pier rocks, by pier (its index on the deck's grid, as <see cref="Lay"/> numbers them), and the
    /// ground with them: the higher of the finished ground and any rock's top, the one ground its piers, the support rule
    /// and the burial rule read (the rock a static non-piece collider, a non-convex mesh as the terrain's).</summary>
    internal sealed class PierRocks
    {
        public static readonly PierRocks None = new(new List<PierRock>());
        public readonly IReadOnlyList<PierRock> All;
        public PierRocks(List<PierRock> all) { All = all; }
        public int Count => All.Count;
        public PierRock? Of(int pier)
        {
            foreach (PierRock r in All) if (r.Pier == pier) return r;
            return null;
        }

        /// <summary>The highest rock top over the point, NaN where none.</summary>
        public float Top(float x, float z)
        {
            float top = float.NaN;
            foreach (PierRock r in All)
            {
                float t = r.Top(x, z);
                if (!float.IsNaN(t) && !(t <= top)) top = t;
            }
            return top;
        }

        /// <summary>The ground <paramref name="ground"/> with the rocks on it (ground not known stays not known).</summary>
        public float On(float ground, float x, float z)
        {
            if (Count == 0 || float.IsNaN(ground)) return ground;
            float t = Top(x, z);
            return float.IsNaN(t) || t <= ground ? ground : t;
        }

        public Func<int, int, float> Over(Func<int, int, float> vertices) =>
            Count == 0 ? vertices : (x, z) => On(vertices(x, z), x, z);

        public Func<Vector2, float> Over(Func<Vector2, float> ground) =>
            Count == 0 ? ground : p => On(ground(p), p.x, p.y);
    }

    /// <summary>
    /// The rock under the pier at <paramref name="along"/> (its index <paramref name="pier"/>) at <paramref name="scale"/>, or
    /// null where none may stand: the pier's biome does not allow one (RoadRules.PierRock, read at its centre), the rock would
    /// reach a Location (RoadLocationProtection: never its pieces or the ground under them), or its footing cross is not wholly
    /// over the rock, or the finished ground under any of the pier's shafts is not known. Its root on the lowest finished ground under the pier's shafts (<paramref name="finished"/>), nested as
    /// the vanilla viaduct's (<see cref="RockNestAlong"/>); its <see cref="PierRock.Low"/> the lowest point under the cross.
    /// </summary>
    internal static PierRock? PierRockOf(RoadCrossing crossing, WorldGenerator world, Func<Vector2, float>? finished, int pier, float along, float scale,
        float minFloor = float.NegativeInfinity)
    {
        Vector2 fromBank = crossing.FromBank, dir = crossing.Direction, side = new(-dir.y, dir.x);
        Vector2 centre = fromBank + dir * along;
        if (!RoadRules.For(RoadBiome.At(world, centre)).PierRock) return null;
        float root = float.PositiveInfinity;
        // Every shaft's ground read and tested: Mathf.Min(NaN, x) is x, so a test of the least alone sees ground not known
        // only under the last shaft read. Ground not known under any shaft roots no rock there.
        for (int si = 0; si < Shafts.Length; si++)
        {
            var (du, v, _) = Shafts[si];
            Vector2 sp = fromBank + dir * (along + du) + side * v;
            float under = finished != null ? finished(sp) : Ground(sp, world);
            if (!float.IsNaN(under) && under < minFloor) under = minFloor;
            if (float.IsNaN(under) || float.IsInfinity(under)) return null;
            root = Mathf.Min(root, under);
        }
        if (float.IsInfinity(root)) return null;
        Vector2 at = fromBank + dir * (along + RockNestAlong * scale) + side * (RockNestAcross * scale);
        float reach = ReachAt(scale);
        if (RoadLocationProtection.BlocksSegment(at, at, reach, default)) return null;
        var rock = new PierRock(pier, new Vector3(at.x, root, at.y), StairLayout.Wrap(BridgeLayout.YawDegrees(dir) + RockTurn), scale, 0f);
        // The footing cross, read every quarter metre: each shaft's footing, its 2 m square.
        float low = float.PositiveInfinity;
        float half = Extents(Footing).u;
        const float step = RockReadStep;
        for (int si = 0; si < Shafts.Length; si++)
        {
            var (du, v, _) = Shafts[si];
            for (float a = -half; a <= half + 1e-3f; a += step)
                for (float b = -half; b <= half + 1e-3f; b += step)
                {
                    Vector2 p = fromBank + dir * (along + du + a) + side * (v + b);
                    float top = rock.Top(p.x, p.y);
                    if (float.IsNaN(top)) return null;
                    float ground = finished != null ? finished(p) : Ground(p, world);
                    if (!float.IsNaN(ground) && ground < minFloor) ground = minFloor;
                    low = Mathf.Min(low, float.IsNaN(ground) ? top : Mathf.Max(top, ground));
                }
        }
        return new PierRock(pier, rock.Root, rock.Yaw, scale, low);
    }

    /// <summary>
    /// The rocks a viaduct's piers stand on: none where the support rule holds the whole viaduct, its deck
    /// and every railing (<see cref="Faults"/>), on its natural or mounded ground. Else, round by round, each pier nearest a
    /// piece at fault takes its next scale that fits (<see cref="PierRockOf"/>, BuriedPieces.PierRockScales, smallest first),
    /// until the whole holds; where no pier at fault can take a larger one, none at all (reject, never protect: a rock only
    /// where it makes the viaduct hold).
    /// </summary>
    private static PierRocks RocksFor(RoadCrossing crossing, WorldGenerator world, int worldSeed,
        Func<int, int, float> vertices, Func<Vector2, float> finished, ViaductSupport.Grounding grounding,
        RoadRules rules, out Layout? solvedLayout)
    {
        solvedLayout = null;
        Dictionary<int, int>? scales = null;
        PierRocks rocks = PierRocks.None;
        float[] steps = BuriedPieces.PierRockScales;
        for (int round = 0; ; round++)
        {
            if (round > 0) grounding.Reset(rocks.Over(vertices));
            Layout layout = Lay(crossing, world, worldSeed, ruin: false, grounding, rocks, rules, finished);
            List<StructurePiece> faults = Faults(crossing, grounding, layout);
            if (faults.Count == 0)
            {
                solvedLayout = layout;
                return rocks;
            }
            if (round > layout.PierTops.Count * steps.Length) return PierRocks.None;
            scales ??= new Dictionary<int, int>();
            var atFault = new HashSet<int>();
            foreach (StructurePiece p in faults)
            {
                float along = crossing.Along(new Vector2(p.Position.x, p.Position.z));
                int best = -1;
                float near = float.PositiveInfinity;
                for (int t = 0; t < layout.PierTops.Count; t++)
                {
                    float d = FloatBits.Abs(layout.PierTops[t] - along);
                    if (d < near - 1e-3f) { near = d; best = t; }
                }
                if (best >= 0) atFault.Add(best);
            }
            bool grown = false;
            var placed = rocks.All.ToDictionary(r => r.Pier);
            foreach (int t in atFault.OrderBy(t => t))
            {
                int key = layout.PierKeys[t];
                for (int s = scales.TryGetValue(key, out int at) ? at + 1 : 0; s < steps.Length; s++)
                {
                    if (PierRockOf(crossing, world, finished, key, layout.PierTops[t], steps[s]) is not PierRock rock) continue;
                    scales[key] = s;
                    placed[key] = rock;
                    grown = true;
                    break;
                }
            }
            if (!grown) return PierRocks.None;
            rocks = new PierRocks(placed.Values.OrderBy(r => r.Pier).ToList());
        }
    }

    /// <summary>What keeps a whole viaduct from holding, read on a copy of its pieces (<see cref="Hold"/>, whole): a piece that
    /// carries the deck or the walk under its margin, or a railing over the deck (<see cref="StructurePieceKind.ViaductParapet"/>:
    /// an arch or a head along its edge, not a bank parapet past its ends, which no pier carries) the rule would leave out.</summary>
    private static List<StructurePiece> Faults(RoadCrossing crossing, ViaductSupport.Grounding grounding, Layout layout)
    {
        var report = new HoldReport();
        Hold(grounding, new List<StructurePiece>(layout.Pieces), ruin: false, report);
        float first = layout.First - Module * 0.5f, last = layout.First + (layout.Modules - 0.5f) * Module;
        bool OverDeck(StructurePiece p) => crossing.Along(new Vector2(p.Position.x, p.Position.z)) is float a && a >= first - 1e-3f && a <= last + 1e-3f;
        return report.Unheld.Concat(report.DroppedPieces.Where(p => p.Kind == StructurePieceKind.ViaductParapet && OverDeck(p))).ToList();
    }
}
