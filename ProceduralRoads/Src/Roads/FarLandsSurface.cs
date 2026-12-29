using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What the optional FarLands mod draws of the roads and planned structures on its distant land (<c>FarLands.FarLandsLand</c>
/// and <c>FarLands.FarLandsPieces</c>): road paint, terrain levelling and staircase cuts (delta), forest clearing over roads and
/// structure walks, the print of a rectangle, planned structure pieces per zone, and which zones changed between two networks.
/// Pure functions of a <see cref="Snapshot"/> taken on the main thread, so FarLands' builder threads read no Unity object and
/// nothing the world changes meanwhile. Who holds the snapshot and speaks to FarLands is FarLandsBridge. The one owner of distant
/// road drawing (docs/OWNERS.md).
/// A tile's paint and delta leave out what the terrain writer leaves out: the zones kept as they are and the fade beside them,
/// and the ground of the locations (RoadLocationProtection.MayPaint). A player who joined another's world has the road points
/// and nothing else: not the locations' places, nor the zones the host keeps as they are, nor structure plans.
/// </summary>
internal static class FarLandsSurface
{
    /// <summary>The FarLands <c>FarLandsLand.ApiVersion</c> contract this integration targets.</summary>
    internal const int SupportedApiVersion = 1;

    /// <summary>The FarLands <c>FarLandsPieces.ApiVersion</c> contract this integration targets.</summary>
    internal const int SupportedPiecesApiVersion = 1;

    /// <summary>Bumped whenever the FarLands road paint, delta, clearing, or fingerprint formula changes so cached FarLands tiles rebuild.</summary>
    internal const uint PrintFormatVersion = 2u;

    /// <summary>Coarsest FarLands sample spacing (metres) at which roads are painted and levelled; coarser LOD tiles return unchanged mask, 0 delta, and print 0.</summary>
    internal const float MaxPaintSpacing = 16f;

    /// <summary>Coarsest FarLands sample spacing (metres) at which road levelling and staircase cuts apply.</summary>
    internal const float MaxDeltaSpacing = MaxPaintSpacing;

    /// <summary>Sample spacing (metres) above which road paint and delta fade smoothly down to <see cref="PaintMinLodFactor"/> at <see cref="MaxPaintSpacing"/>.</summary>
    internal const float PaintFadeStartSpacing = 4f;

    /// <summary>Minimum paint/delta strength multiplier at <see cref="MaxPaintSpacing"/> so coarse distant tiles stay subtle rather than thick ribbons.</summary>
    internal const float PaintMinLodFactor = 0.25f;

    /// <summary>Maximum <c>ZoneChanged</c> notifications pushed to FarLands in a single frame (matches FarLands' per-frame cap).</summary>
    internal const int MaxZoneUpdatesPerFrame = 256;

    [Flags]
    internal enum ZoneFlags : byte
    {
        None = 0,
        Paint = 1,
        Delta = 2,
        Clear = 4,
    }

    /// <summary>One zone some road paint, terrain delta, or forest clearing reaches: its terrain print, forest clearing print,
    /// activity flags, and whether a zone kept as it is lies beside it.</summary>
    internal readonly struct Zone
    {
        internal readonly uint Print;
        internal readonly uint ClearPrint;
        internal readonly bool HasPaint;
        internal readonly bool HasDelta;
        internal readonly bool HasClear;
        internal readonly bool SeamNear;

        internal Zone(uint print, uint clearPrint, bool hasPaint, bool hasDelta, bool hasClear, bool seamNear)
        {
            Print = print;
            ClearPrint = clearPrint;
            HasPaint = hasPaint;
            HasDelta = hasDelta;
            HasClear = hasClear;
            SeamNear = seamNear;
        }
    }

    /// <summary>Immutable per-zone forest clearing for planned bridges and staircases: their walking surfaces and staircase clear areas.</summary>
    internal sealed class StructureClearing
    {
        internal readonly StairSupport.Walk[] Walks;
        internal readonly (Vector2 Centre, float Radius)[] ClearAreas;
        internal readonly uint Print;

        internal StructureClearing(StairSupport.Walk[] walks, (Vector2 Centre, float Radius)[] clearAreas, uint print)
        {
            Walks = walks;
            ClearAreas = clearAreas;
            Print = print;
        }
    }

    /// <summary>Immutable per-zone planned structure pieces ready for <c>FarLandsPieces.SetZone</c>.</summary>
    internal sealed class ZonePieces
    {
        internal readonly int[] Prefabs;
        internal readonly Vector3[] Positions;
        internal readonly Quaternion[] Rotations;
        internal readonly float[]? Scales;
        internal readonly uint Print;

        internal ZonePieces(int[] prefabs, Vector3[] positions, Quaternion[] rotations, float[]? scales, uint print)
        {
            Prefabs = prefabs;
            Positions = positions;
            Rotations = rotations;
            Scales = scales;
            Print = print;
        }
    }

    internal readonly struct CellZone
    {
        internal readonly ulong TerrainSum;
        internal readonly int TerrainCount;
        internal readonly ulong ClearSum;
        internal readonly int ClearCount;
        internal readonly ZoneFlags Flags;

        internal CellZone(ulong terrainSum, int terrainCount, ulong clearSum, int clearCount, ZoneFlags flags)
        {
            TerrainSum = terrainSum;
            TerrainCount = terrainCount;
            ClearSum = clearSum;
            ClearCount = clearCount;
            Flags = flags;
        }
    }

    /// <summary>One grid cell's stored points and what they add to the prints of the zones they reach. Kept from one snapshot to
    /// the next while the cell's array and batter rules are the same.</summary>
    internal sealed class Cell
    {
        internal readonly RoadSpatialGrid.RoadPoint[] Points;
        internal readonly bool Painted;
        internal readonly bool Levelled;
        internal readonly bool HasCut;
        internal readonly bool Walked;

        /// <summary>Whether <paramref name="ground"/>'s locations are still ready for it, their bodies measured there: a location made
        /// ready again is another object, its body not measured yet.</summary>
        internal bool BodiesIn(RoadLocationProtection.PaintGround ground)
        {
            bool all = true;
            foreach (Vector2 location in Into) all &= ground.MeasureBody(location);
            return all;
        }

        /// <summary>Whether the same array always gives this same cell: no point of it was hidden (an island still being built), and
        /// every location its points go into was ready. The footprints round it are compared apart (RoadLocationProtection.PaintGround.SameFootprints).</summary>
        internal readonly bool Settled;
        internal readonly float MaxWidth;
        internal readonly float MaxCutReach;
        private readonly KeyValuePair<Vector2s, CellZone>[] m_reaches;
        /// <summary>The ready locations its points go into, each once.</summary>
        internal readonly Vector2[] Into;

        internal KeyValuePair<Vector2s, CellZone>[] Reaches => m_reaches;

        internal Cell(RoadSpatialGrid.RoadPoint[] points, bool painted, bool levelled, bool hasCut, bool walked, bool settled,
            float maxWidth, float maxCutReach, KeyValuePair<Vector2s, CellZone>[] reaches, Vector2[] into)
        {
            Points = points;
            Painted = painted;
            Levelled = levelled;
            HasCut = hasCut;
            Walked = walked;
            Settled = settled;
            MaxWidth = maxWidth;
            MaxCutReach = maxCutReach;
            m_reaches = reaches;
            Into = into;
        }
    }

    /// <summary>The shown road network and planned structures as the distant view reads them, never changed once made. It shares
    /// the grid's own arrays (RoadSpatialGrid.CellsNow), so it holds no second copy of the points.</summary>
    internal sealed class Snapshot
    {
        internal readonly Dictionary<Vector2s, Zone> Zones;
        internal readonly Dictionary<Vector2i, Cell> Cells;
        internal readonly CrossIslandReads.View View;
        internal readonly HashSet<Vector2s>? Excluded;
        internal readonly RoadLocationProtection.PaintGround Ground;
        internal readonly WorldGenerator? World;
        internal readonly RoadRules Rules;
        internal readonly float MaxRoadWidth;
        internal readonly float MaxCutReach;
        internal readonly float MaxBatterExtra;
        internal readonly Dictionary<Vector2s, StructureClearing> StructureClear;
        internal readonly Dictionary<Vector2s, ZonePieces> Pieces;
        internal readonly Dictionary<(int, int), float>? WalkFloors;

        internal Snapshot(Dictionary<Vector2s, Zone> zones, Dictionary<Vector2i, Cell> cells, CrossIslandReads.View view,
            HashSet<Vector2s>? excluded, RoadLocationProtection.PaintGround ground, WorldGenerator? world, RoadRules rules,
            float maxRoadWidth, float maxCutReach, float maxBatterExtra,
            Dictionary<Vector2s, StructureClearing> structureClear, Dictionary<Vector2s, ZonePieces> pieces,
            Dictionary<(int, int), float>? walkFloors = null)
        {
            Zones = zones;
            Cells = cells;
            View = view;
            Excluded = excluded;
            Ground = ground;
            World = world;
            Rules = rules;
            MaxRoadWidth = maxRoadWidth;
            MaxCutReach = maxCutReach;
            MaxBatterExtra = maxBatterExtra;
            StructureClear = structureClear;
            Pieces = pieces;
            WalkFloors = walkFloors;
        }
    }

    internal sealed class CapturedStructures
    {
        internal readonly Dictionary<Vector2s, List<StructurePiece>> PiecesByZone;
        internal readonly Dictionary<Vector2s, (List<StairSupport.Walk> Walks, List<(Vector3 Centre, float Radius)> Areas)> ClearByZone;

        internal CapturedStructures(
            Dictionary<Vector2s, List<StructurePiece>> piecesByZone,
            Dictionary<Vector2s, (List<StairSupport.Walk>, List<(Vector3, float)>)> clearByZone)
        {
            PiecesByZone = piecesByZone;
            ClearByZone = clearByZone;
        }
    }

    /// <summary>What a snapshot of the network shown now is built from, held as it is now; null while the locations cannot be read
    /// yet (RoadLocationProtection.CapturePaintGround). Main thread; the snapshot itself (<see cref="Facts.Build"/>) is then built on
    /// any.</summary>
    internal static Facts? Capture()
    {
        if (RoadLocationProtection.CapturePaintGround() is not RoadLocationProtection.PaintGround ground)
            return null;
        CrossIslandReads.View view = CrossIslandReads.Capture();
        WorldGenerator? world = WorldGenerator.instance;
        RoadRules rules = RoadRules.OfNetwork;
        CapturedStructures? structures = CaptureStructures(world);
        Dictionary<(int, int), float>? walkFloors = StairStructures.SnapshotWalkFloors(view);
        return new Facts(RoadSpatialGrid.CellsNow(), view, NetworkCutoff.ExcludedNow(), ground, world, rules, structures, walkFloors);
    }

    private static CapturedStructures? CaptureStructures(WorldGenerator? world)
    {
        if (world == null || RoadLifecycleManager.WorkersOwnWorld || RoadLifecycleManager.LoadingNetwork ||
            !RoadLifecycleManager.HoldsTheNetwork || !StructurePlans.HasPlans)
            return null;

        List<Vector2s> plannedZones = StructurePlans.PlannedZones;
        HashSet<Vector2s> walkZones = StructurePlans.ZonesWithWalks();
        if (plannedZones.Count == 0 && walkZones.Count == 0)
            return null;

        var piecesByZone = new Dictionary<Vector2s, List<StructurePiece>>(plannedZones.Count, RoadGridComparer.Instance);
        for (int i = 0; i < plannedZones.Count; i++)
        {
            Vector2s zone = plannedZones[i];
            if (NetworkCutoff.Excludes(zone)) continue;
            if (StructurePlans.BuildablePlanFor(zone) is { Count: > 0 } plan)
                piecesByZone[zone] = new List<StructurePiece>(plan);
        }

        var clearZones = new HashSet<Vector2s>(walkZones, RoadGridComparer.Instance);
        for (int i = 0; i < plannedZones.Count; i++) clearZones.Add(plannedZones[i]);
        var clearByZone = new Dictionary<Vector2s, (List<StairSupport.Walk>, List<(Vector3, float)>)>(clearZones.Count, RoadGridComparer.Instance);
        foreach (Vector2s zone in clearZones)
        {
            if (NetworkCutoff.Excludes(zone)) continue;
            List<StairSupport.Walk> walks = StructurePlans.WalksNear(zone);
            List<(Vector3 centre, float radius)> areas = StructurePlans.ClearAreas(zone);
            if (walks.Count > 0 || areas.Count > 0)
                clearByZone[zone] = (walks, areas);
        }

        return piecesByZone.Count == 0 && clearByZone.Count == 0 ? null : new CapturedStructures(piecesByZone, clearByZone);
    }

    /// <summary><see cref="Capture"/>.</summary>
    internal sealed class Facts
    {
        private readonly KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>[] m_cells;
        private readonly CrossIslandReads.View m_view;
        private readonly HashSet<Vector2s>? m_excluded;
        private readonly RoadLocationProtection.PaintGround m_ground;
        private readonly WorldGenerator? m_world;
        private readonly RoadRules m_rules;
        private readonly CapturedStructures? m_structures;
        private readonly Dictionary<(int, int), float>? m_walkFloors;

        internal Facts(KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>[] cells, CrossIslandReads.View view, HashSet<Vector2s>? excluded,
            RoadLocationProtection.PaintGround ground, WorldGenerator? world = null, RoadRules? rules = null,
            CapturedStructures? structures = null, Dictionary<(int, int), float>? walkFloors = null)
        {
            m_cells = cells;
            m_view = view;
            m_excluded = excluded;
            m_ground = ground;
            m_world = world;
            m_rules = rules ?? RoadRules.Default;
            m_structures = structures;
            m_walkFloors = walkFloors;
        }

        internal Snapshot Build(Snapshot? previous)
        {
            Dictionary<Vector2s, StructureClearing>? structureClear = null;
            Dictionary<Vector2s, ZonePieces>? pieces = null;
            if (m_structures != null)
            {
                structureClear = BuildStructureClearing(m_structures.ClearByZone, previous?.StructureClear);
                pieces = BuildZonePieces(m_structures.PiecesByZone, previous?.Pieces);
            }
            return FarLandsSurface.Build(m_cells, m_view, m_excluded, m_ground, previous, m_world, m_rules, structureClear, pieces, m_walkFloors);
        }
    }

    /// <summary>The snapshot of the parts given, the cells whose points are <paramref name="previous"/>'s own taken from it. Any
    /// thread.</summary>
    internal static Snapshot Build(IReadOnlyCollection<KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>> cells, CrossIslandReads.View view,
        HashSet<Vector2s>? excluded, RoadLocationProtection.PaintGround ground, Snapshot? previous,
        WorldGenerator? world = null, RoadRules? rules = null,
        Dictionary<Vector2s, StructureClearing>? structureClear = null,
        Dictionary<Vector2s, ZonePieces>? pieces = null,
        Dictionary<(int, int), float>? walkFloors = null)
    {
        RoadRules activeRules = rules ?? RoadRules.Default;
        float maxBatterExtra = MaxBatterFor(activeRules);
        var kept = new Dictionary<Vector2i, Cell>(cells.Count, RoadGridComparer.Instance);
        var sums = new Dictionary<Vector2s, (ulong terrainSum, int terrainCount, ulong clearSum, int clearCount, ZoneFlags flags)>(RoadGridComparer.Instance);
        float maxWidth = RoadConstants.RoadWidth;
        float maxCutReach = RoadTerrainModifier.StairCutReach;

        if (previous != null && (!previous.Ground.SameFootprints(ground) || !SameRules(previous.Rules, activeRules)))
            previous = null;

        foreach (var entry in cells)
        {
            if (entry.Value.Length == 0) continue;
            if (previous == null || !previous.Cells.TryGetValue(entry.Key, out Cell? cell) || !cell.Settled || !ReferenceEquals(cell.Points, entry.Value)
                || !cell.BodiesIn(ground))
                cell = ReadCell(entry.Key, entry.Value, view, ground, maxBatterExtra);
            kept[entry.Key] = cell;
            if (cell.MaxWidth > maxWidth) maxWidth = cell.MaxWidth;
            if (cell.MaxCutReach > maxCutReach) maxCutReach = cell.MaxCutReach;
            foreach (var reach in cell.Reaches)
            {
                if (excluded != null && excluded.Contains(reach.Key)) continue;
                sums.TryGetValue(reach.Key, out var had);
                CellZone cz = reach.Value;
                sums[reach.Key] = (
                    unchecked(had.terrainSum + cz.TerrainSum),
                    had.terrainCount + cz.TerrainCount,
                    unchecked(had.clearSum + cz.ClearSum),
                    had.clearCount + cz.ClearCount,
                    had.flags | cz.Flags);
            }
        }

        if (walkFloors != null && walkFloors.Count > 0)
        {
            foreach (var kv in walkFloors)
            {
                int zx = RoadConstants.ZoneIndex(kv.Key.Item1);
                int zz = RoadConstants.ZoneIndex(kv.Key.Item2);
                if (zx < short.MinValue || zx > short.MaxValue || zz < short.MinValue || zz > short.MaxValue) continue;
                var zone = new Vector2s((short)zx, (short)zz);
                if (excluded != null && excluded.Contains(zone)) continue;
                if (!sums.TryGetValue(zone, out var had) || (had.flags & ZoneFlags.Delta) == 0) continue;
                sums[zone] = (
                    unchecked(had.terrainSum + HashWalkFloor(kv.Key.Item1, kv.Key.Item2, kv.Value)),
                    had.terrainCount + 1,
                    had.clearSum,
                    had.clearCount,
                    had.flags);
            }
        }

        Dictionary<Vector2s, StructureClearing> clearMap = structureClear ?? new Dictionary<Vector2s, StructureClearing>(RoadGridComparer.Instance);
        foreach (var kv in clearMap)
        {
            if (excluded != null && excluded.Contains(kv.Key)) continue;
            sums.TryGetValue(kv.Key, out var had);
            sums[kv.Key] = (
                had.terrainSum,
                had.terrainCount,
                unchecked(had.clearSum + SplitMix64(kv.Value.Print ^ 0x53545243UL)),
                had.clearCount + 1,
                had.flags | ZoneFlags.Clear);
        }

        Dictionary<Vector2s, ZonePieces> pieceMap;
        if (pieces == null)
            pieceMap = new Dictionary<Vector2s, ZonePieces>(RoadGridComparer.Instance);
        else if (excluded != null && excluded.Count > 0)
        {
            pieceMap = new Dictionary<Vector2s, ZonePieces>(pieces.Count, RoadGridComparer.Instance);
            foreach (var kv in pieces)
                if (!excluded.Contains(kv.Key)) pieceMap[kv.Key] = kv.Value;
        }
        else
            pieceMap = pieces;

        ulong rulesHash = HashRules(activeRules);
        var zones = new Dictionary<Vector2s, Zone>(sums.Count, RoadGridComparer.Instance);
        foreach (var kv in sums)
        {
            var entry = kv.Value;
            uint seam = excluded != null ? NetworkCutoff.SeamZones(kv.Key, excluded) : 0u;
            uint terrainPrint = entry.terrainCount > 0
                ? FinalizeZonePrint(unchecked(entry.terrainSum ^ rulesHash), (uint)entry.terrainCount, seam, ground.Known)
                : 0u;
            uint clearPrint = entry.clearCount > 0
                ? FinalizeZonePrint(entry.clearSum, (uint)entry.clearCount, seam, ground.Known)
                : 0u;
            zones[kv.Key] = new Zone(
                terrainPrint,
                clearPrint,
                (entry.flags & ZoneFlags.Paint) != 0,
                (entry.flags & ZoneFlags.Delta) != 0,
                (entry.flags & ZoneFlags.Clear) != 0,
                seam != 0u);
        }

        return new Snapshot(zones, kept, view, excluded, ground, world, activeRules, maxWidth, maxCutReach, maxBatterExtra,
            clearMap, pieceMap, walkFloors);
    }

    /// <summary>Converts per-zone buildable structure pieces into immutable <see cref="ZonePieces"/> records ready for <c>FarLandsPieces.SetZone</c>.</summary>
    internal static Dictionary<Vector2s, ZonePieces> BuildZonePieces(
        IReadOnlyDictionary<Vector2s, List<StructurePiece>> byZone,
        IReadOnlyDictionary<Vector2s, ZonePieces>? previous = null)
    {
        var result = new Dictionary<Vector2s, ZonePieces>(byZone.Count, RoadGridComparer.Instance);
        foreach (var kv in byZone)
        {
            List<StructurePiece> list = kv.Value;
            if (list == null || list.Count == 0) continue;

            int cap = list.Count;
            var prefabs = new int[cap];
            var positions = new Vector3[cap];
            var rotations = new Quaternion[cap];
            float[]? scales = null;
            ulong hashSum = 0ul;
            int n = 0;

            // Filter any malformed piece defensively so FarLandsPieces.SetZone never throws on non-finite coordinates or zero scale.
            for (int i = 0; i < cap; i++)
            {
                StructurePiece p = list[i];
                if (string.IsNullOrEmpty(p.Prefab)) continue;
                Quaternion rot = StructurePlacement.Rotation(p);
                float scale = StructurePiece.Scaled(p.Prefab) ? p.Scale : 1f;
                if (!ManualRoadDraft.IsFinite(p.Position.x + p.Position.y + p.Position.z) ||
                    !ManualRoadDraft.IsFinite(rot.x + rot.y + rot.z + rot.w) ||
                    !ManualRoadDraft.IsFinite(scale) || scale == 0f)
                    continue;
                int prefabHash = p.Prefab.GetStableHashCode();
                prefabs[n] = prefabHash;
                positions[n] = p.Position;
                rotations[n] = rot;
                if (scale != 1f)
                {
                    if (scales == null)
                    {
                        scales = new float[cap];
                        for (int j = 0; j < n; j++) scales[j] = 1f;
                    }
                    scales[n] = scale;
                }
                else if (scales != null)
                {
                    scales[n] = 1f;
                }
                hashSum = unchecked(hashSum + HashPiece(prefabHash, p.Position, rot, scale));
                n++;
            }
            if (n == 0) continue;

            ulong folded = SplitMix64(hashSum ^ ((ulong)(uint)n << 32));
            uint print = (uint)(folded ^ (folded >> 32));
            if (print == 0u) print = 1u;

            if (previous != null && previous.TryGetValue(kv.Key, out ZonePieces? had) &&
                had.Print == print && had.Prefabs.Length == n)
            {
                result[kv.Key] = had;
                continue;
            }

            if (n < cap)
            {
                Array.Resize(ref prefabs, n);
                Array.Resize(ref positions, n);
                Array.Resize(ref rotations, n);
                if (scales != null) Array.Resize(ref scales, n);
            }
            result[kv.Key] = new ZonePieces(prefabs, positions, rotations, scales, print);
        }
        return result;
    }

    internal static Dictionary<Vector2s, StructureClearing> BuildStructureClearing(
        IReadOnlyDictionary<Vector2s, (List<StairSupport.Walk> Walks, List<(Vector3 Centre, float Radius)> Areas)> byZone,
        IReadOnlyDictionary<Vector2s, StructureClearing>? previous = null)
    {
        var result = new Dictionary<Vector2s, StructureClearing>(byZone.Count, RoadGridComparer.Instance);
        foreach (var kv in byZone)
        {
            List<StairSupport.Walk> walks = kv.Value.Walks;
            List<(Vector3 Centre, float Radius)> areas = kv.Value.Areas;
            int walkCount = walks?.Count ?? 0;
            int areaCount = areas?.Count ?? 0;
            if (walkCount == 0 && areaCount == 0) continue;

            ulong sum = 0ul;
            for (int i = 0; i < walkCount; i++)
            {
                StairSupport.Walk w = walks![i];
                sum = unchecked(sum + HashWalk(in w));
            }
            for (int i = 0; i < areaCount; i++)
            {
                var (centre, radius) = areas![i];
                sum = unchecked(sum + HashClearArea(new Vector2(centre.x, centre.z), radius));
            }
            ulong folded = SplitMix64(sum ^ ((ulong)(uint)walkCount << 32) ^ ((ulong)(uint)areaCount << 16));
            uint print = (uint)(folded ^ (folded >> 32));
            if (print == 0u) print = 1u;

            if (previous != null && previous.TryGetValue(kv.Key, out StructureClearing? had) &&
                had.Print == print && had.Walks.Length == walkCount && had.ClearAreas.Length == areaCount)
            {
                result[kv.Key] = had;
                continue;
            }

            StairSupport.Walk[] walkArr = walkCount > 0 ? walks!.ToArray() : Array.Empty<StairSupport.Walk>();
            (Vector2 Centre, float Radius)[] areaArr;
            if (areaCount > 0)
            {
                areaArr = new (Vector2, float)[areaCount];
                for (int i = 0; i < areaCount; i++)
                    areaArr[i] = (new Vector2(areas![i].Centre.x, areas[i].Centre.z), areas[i].Radius);
            }
            else
            {
                areaArr = Array.Empty<(Vector2, float)>();
            }

            result[kv.Key] = new StructureClearing(walkArr, areaArr, print);
        }
        return result;
    }

    /// <summary>How far from a point as wide as <paramref name="width"/> its paint goes at the coarsest spacing drawn.</summary>
    private static float PaintReach(float width) => RoadProfile.PaintEdge(width) + MaxPaintSpacing * 0.5f;

    /// <summary>How far from a levelled road point its terrain levelling can reach.</summary>
    private static float DeltaReach(float width, float maxBatterExtra) =>
        RoadTerrainModifier.MaxInfluenceRadius(width, maxBatterExtra);

    /// <summary>How far from a walked road point its forest clear area extends (matches RoadClearAreaManager).</summary>
    private static float ClearReach(float width) => width * RoadConstants.VegetationClearMultiplier;

    private static float MaxBatterFor(RoadRules rules) =>
        rules.BatterPerMetre > 0f && rules.BatterMaxExtra > 0f
            ? RoadTerrainModifier.BatterExtra(RoadConstants.TerrainDeltaMax, rules.BatterPerMetre, rules.BatterThreshold, rules.BatterMaxExtra)
            : 0f;

    private static Cell ReadCell(Vector2i at, RoadSpatialGrid.RoadPoint[] points, CrossIslandReads.View view,
        RoadLocationProtection.PaintGround ground, float maxBatterExtra)
    {
        var reaches = new Dictionary<Vector2s, CellZone>(RoadGridComparer.Instance);
        var into = new List<Vector2>();
        bool painted = false, levelled = false, hasCut = false, walked = false, settled = true;
        float maxWidth = 0f;
        float maxCutReach = 0f;
        float maxReach = 0f;

        for (int i = 0; i < points.Length; i++)
        {
            RoadSpatialGrid.RoadPoint rp = points[i];
            if (rp.w > maxWidth) maxWidth = rp.w;
            if (rp.Painted)
            {
                float r = PaintReach(rp.w);
                if (r > maxReach) maxReach = r;
            }
            if (rp.Levelled)
            {
                float r = DeltaReach(rp.w, maxBatterExtra);
                if (r > maxReach) maxReach = r;
            }
            if (rp.cutOnly)
            {
                float r = RoadTerrainModifier.CutReach(rp.w);
                if (r > maxCutReach) maxCutReach = r;
                if (r > maxReach) maxReach = r;
            }
            if (rp.Walked)
            {
                float r = ClearReach(rp.w);
                if (r > maxReach) maxReach = r;
            }
        }

        // The footprints any paint, delta, or clearing of this cell's own points can meet.
        List<RoadLocationProtection.Footprint> footprints = ground.Near(
            new Vector2(at.x * RoadSpatialGrid.GridSize, at.y * RoadSpatialGrid.GridSize),
            RoadSpatialGrid.GridSize * 0.71f + maxReach);

        for (int i = 0; i < points.Length; i++)
        {
            RoadSpatialGrid.RoadPoint rp = points[i];
            bool isPainted = rp.Painted;
            bool isLevelled = rp.Levelled;
            bool isCut = rp.cutOnly;
            bool isWalked = rp.Walked;
            if (!isPainted && !isLevelled && !isCut && !isWalked) continue;

            if (!view.Sees(rp.island)) { settled = false; continue; }
            if (isPainted) painted = true;
            if (isLevelled) levelled = true;
            if (isCut) hasCut = true;
            if (isWalked) walked = true;

            bool bound = rp.intoLocation && !float.IsNaN(rp.location.x), body = bound && ground.MeasureBody(rp.location);
            if (bound && !body) settled = false;
            if (body && !into.Contains(rp.location)) into.Add(rp.location);

            // A point is stored in every cell it reaches; its own cell alone counts it.
            Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
            if (home.x != at.x || home.y != at.y) continue;

            float terrainReach = 0f;
            if (isPainted) terrainReach = Mathf.Max(terrainReach, PaintReach(rp.w));
            if (isLevelled) terrainReach = Mathf.Max(terrainReach, DeltaReach(rp.w, maxBatterExtra));
            if (isCut) terrainReach = Mathf.Max(terrainReach, RoadTerrainModifier.CutReach(rp.w));
            float clearReach = isWalked ? ClearReach(rp.w) : 0f;
            float footprintReach = Mathf.Max(terrainReach, clearReach);

            ulong hash = HashPoint(in rp, bound, body);
            foreach (RoadLocationProtection.Footprint f in footprints)
                if ((rp.p - f.Centre).magnitude <= f.Radius + footprintReach)
                {
                    hash = unchecked(hash + HashFootprint(in f));
                    if (isCut && ground.MeasureBody(f.Centre) && !into.Contains(f.Centre))
                        into.Add(f.Centre);
                }

            if (terrainReach > 0f)
            {
                ZoneFlags tf = (isPainted ? ZoneFlags.Paint : ZoneFlags.None) | ((isLevelled || isCut) ? ZoneFlags.Delta : ZoneFlags.None);
                int x0 = ClampShort(RoadConstants.ZoneIndex(rp.p.x - terrainReach)), x1 = ClampShort(RoadConstants.ZoneIndex(rp.p.x + terrainReach));
                int z0 = ClampShort(RoadConstants.ZoneIndex(rp.p.y - terrainReach)), z1 = ClampShort(RoadConstants.ZoneIndex(rp.p.y + terrainReach));
                for (int zx = x0; zx <= x1; zx++)
                    for (int zz = z0; zz <= z1; zz++)
                    {
                        var zone = new Vector2s((short)zx, (short)zz);
                        reaches.TryGetValue(zone, out CellZone had);
                        reaches[zone] = new CellZone(unchecked(had.TerrainSum + hash), had.TerrainCount + 1, had.ClearSum, had.ClearCount, had.Flags | tf);
                    }
            }

            if (clearReach > 0f)
            {
                int x0 = ClampShort(RoadConstants.ZoneIndex(rp.p.x - clearReach)), x1 = ClampShort(RoadConstants.ZoneIndex(rp.p.x + clearReach));
                int z0 = ClampShort(RoadConstants.ZoneIndex(rp.p.y - clearReach)), z1 = ClampShort(RoadConstants.ZoneIndex(rp.p.y + clearReach));
                for (int zx = x0; zx <= x1; zx++)
                    for (int zz = z0; zz <= z1; zz++)
                    {
                        var zone = new Vector2s((short)zx, (short)zz);
                        reaches.TryGetValue(zone, out CellZone had);
                        reaches[zone] = new CellZone(had.TerrainSum, had.TerrainCount, unchecked(had.ClearSum + hash), had.ClearCount + 1, had.Flags | ZoneFlags.Clear);
                    }
            }
        }

        var list = new KeyValuePair<Vector2s, CellZone>[reaches.Count];
        int n = 0;
        foreach (var kv in reaches) list[n++] = kv;
        return new Cell(points, painted, levelled, hasCut, walked, settled, maxWidth, maxCutReach, list, into.ToArray());
    }

    /// <summary>FarLands' <c>print(minX, minZ, maxX, maxZ, spacing)</c>: one number for every road or structure the rectangle
    /// affects at that spacing, the same for the same roads in every session, 0 for none. <c>spacing == 0</c> answers FarLands'
    /// forest cells (clearing over roads, bridges, and staircases); <c>0 &lt; spacing &lt;= MaxPaintSpacing</c> answers far land
    /// tiles (paint and terrain delta). Any thread.</summary>
    internal static uint Print(Snapshot? snapshot, float minX, float minZ, float maxX, float maxZ, float spacing)
    {
        if (snapshot == null || snapshot.Zones.Count == 0 ||
            !ManualRoadDraft.IsFinite(spacing) || spacing < 0f || spacing > MaxPaintSpacing ||
            !ManualRoadDraft.IsFinite(minX) || !ManualRoadDraft.IsFinite(minZ) ||
            !ManualRoadDraft.IsFinite(maxX) || !ManualRoadDraft.IsFinite(maxZ))
            return 0u;

        bool forestQuery = spacing == 0f;
        if (minX > maxX) (minX, maxX) = (maxX, minX);
        if (minZ > maxZ) (minZ, maxZ) = (maxZ, minZ);

        int x0 = ClampShort(RoadConstants.ZoneIndex(minX));
        int x1 = ClampShort(RoadConstants.ZoneIndex(maxX));
        int z0 = ClampShort(RoadConstants.ZoneIndex(minZ));
        int z1 = ClampShort(RoadConstants.ZoneIndex(maxZ));

        ulong sum = 0ul;
        int matched = 0;
        long rectZones = (long)(x1 - x0 + 1) * (z1 - z0 + 1);

        if (rectZones <= (long)snapshot.Zones.Count * 2L)
        {
            for (int zx = x0; zx <= x1; zx++)
                for (int zz = z0; zz <= z1; zz++)
                {
                    if (snapshot.Zones.TryGetValue(new Vector2s((short)zx, (short)zz), out Zone zp))
                    {
                        uint zonePrint = forestQuery ? zp.ClearPrint : zp.Print;
                        if (zonePrint != 0u)
                        {
                            sum = unchecked(sum + MixZoneContribution(zx, zz, zonePrint));
                            matched++;
                        }
                    }
                }
        }
        else
        {
            foreach (var kv in snapshot.Zones)
            {
                Vector2s z = kv.Key;
                if (z.x >= x0 && z.x <= x1 && z.y >= z0 && z.y <= z1)
                {
                    uint zonePrint = forestQuery ? kv.Value.ClearPrint : kv.Value.Print;
                    if (zonePrint != 0u)
                    {
                        sum = unchecked(sum + MixZoneContribution(z.x, z.y, zonePrint));
                        matched++;
                    }
                }
            }
        }

        if (matched == 0) return 0u;
        ulong kindBit = forestQuery ? 0x80000000UL : 0UL;
        ulong folded = SplitMix64(sum ^ ((ulong)(uint)matched << 32) ^ ((ulong)PrintFormatVersion << 16) ^ kindBit);
        uint result = (uint)(folded ^ (folded >> 32));
        return result == 0u ? 1u : result;
    }

    private static bool TryGetZone(Snapshot? snapshot, float x, float z, out int zx, out int zz, out Vector2s zone, out Zone here)
    {
        zx = 0; zz = 0; zone = default; here = default;
        if (snapshot == null || snapshot.Zones.Count == 0 || !ManualRoadDraft.IsFinite(x) || !ManualRoadDraft.IsFinite(z))
            return false;
        zx = RoadConstants.ZoneIndex(x);
        zz = RoadConstants.ZoneIndex(z);
        if (zx < short.MinValue || zx > short.MaxValue || zz < short.MinValue || zz > short.MaxValue)
            return false;
        zone = new Vector2s((short)zx, (short)zz);
        return snapshot.Zones.TryGetValue(zone, out here);
    }

    /// <summary>FarLands' <c>cleared(x, z)</c>: true where natural trees, rocks, and understorey must not stand in an ungenerated
    /// zone (walked roads and planned bridge/staircase walks and clear areas). Any thread.</summary>
    internal static bool Cleared(Snapshot? snapshot, float x, float z)
    {
        if (!TryGetZone(snapshot, x, z, out _, out _, out Vector2s zone, out Zone here) || !here.HasClear)
            return false;

        var pos = new Vector2(x, z);

        if (snapshot!.StructureClear.TryGetValue(zone, out StructureClearing? sc))
        {
            if (sc.Walks.Length > 0 && VegetationClearing.OnWalk(sc.Walks, pos, body: null))
                return true;
            for (int i = 0; i < sc.ClearAreas.Length; i++)
            {
                var (centre, radius) = sc.ClearAreas[i];
                if (FloatBits.Abs(x - centre.x) <= radius && FloatBits.Abs(z - centre.y) <= radius)
                    return true;
            }
        }

        float searchReach = ClearReach(snapshot.MaxRoadWidth);
        Vector2i minCell = RoadSpatialGrid.GetRoadGrid(x - searchReach, z - searchReach);
        Vector2i maxCell = RoadSpatialGrid.GetRoadGrid(x + searchReach, z + searchReach);
        CrossIslandReads.View view = snapshot.View;

        for (int gy = minCell.y; gy <= maxCell.y; gy++)
        {
            for (int gx = minCell.x; gx <= maxCell.x; gx++)
            {
                if (!snapshot.Cells.TryGetValue(new Vector2i(gx, gy), out Cell? cell) || !cell.Walked) continue;
                RoadSpatialGrid.RoadPoint[] points = cell.Points;
                for (int i = 0; i < points.Length; i++)
                {
                    RoadSpatialGrid.RoadPoint rp = points[i];
                    if (!rp.Walked || !view.Sees(rp.island)) continue;
                    Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
                    if (home.x != gx || home.y != gy) continue;
                    float r = ClearReach(rp.w);
                    if (FloatBits.Abs(x - rp.p.x) > r || FloatBits.Abs(z - rp.p.y) > r) continue;
                    if (!snapshot.Ground.Allows(pos, rp.intoLocation, rp.location)) continue;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>FarLands' <c>delta(x, z, spacing)</c>: metres added to the natural far land at (<paramref name="x"/>,
    /// <paramref name="z"/>) for road levelling and staircase cuts; 0 where untouched or where FarLands already holds the zone's
    /// saved terrain edits (<paramref name="playerEdited"/>). Any thread.</summary>
    internal static float Delta(Snapshot? snapshot, float x, float z, float spacing, Func<int, int, bool>? playerEdited)
    {
        if (snapshot?.World == null ||
            !ManualRoadDraft.IsFinite(spacing) || spacing <= 0f || spacing > MaxDeltaSpacing ||
            !TryGetZone(snapshot, x, z, out int zx, out int zz, out _, out Zone here) || !here.HasDelta)
            return 0f;

        var pos = new Vector2(x, z);
        float maxRoadReach = DeltaReach(snapshot.MaxRoadWidth, snapshot.MaxBatterExtra);
        float searchReach = Mathf.Max(maxRoadReach, snapshot.MaxCutReach);
        Vector2i minCell = RoadSpatialGrid.GetRoadGrid(x - searchReach, z - searchReach);
        Vector2i maxCell = RoadSpatialGrid.GetRoadGrid(x + searchReach, z + searchReach);
        CrossIslandReads.View view = snapshot.View;

        // Pass 1: cheap reach check and cut evaluation (neither reads the world generator).
        bool anyLevelledInReach = false;
        float lowestCut = float.PositiveInfinity;

        for (int gy = minCell.y; gy <= maxCell.y; gy++)
        {
            for (int gx = minCell.x; gx <= maxCell.x; gx++)
            {
                if (!snapshot.Cells.TryGetValue(new Vector2i(gx, gy), out Cell? cell) || (!cell.Levelled && !cell.HasCut)) continue;
                RoadSpatialGrid.RoadPoint[] points = cell.Points;
                for (int i = 0; i < points.Length; i++)
                {
                    RoadSpatialGrid.RoadPoint rp = points[i];
                    if (!rp.Levelled && !rp.cutOnly) continue;
                    if (!view.Sees(rp.island)) continue;
                    Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
                    if (home.x != gx || home.y != gy) continue;
                    if (rp.cutOnly)
                    {
                        float h = RoadTerrainModifier.CutHeightAt(rp.p, rp.h, rp.w * 0.5f, pos);
                        if (h < lowestCut) lowestCut = h;
                    }
                    else if (!anyLevelledInReach)
                    {
                        float maxR = DeltaReach(rp.w, snapshot.MaxBatterExtra);
                        float dx = x - rp.p.x;
                        float dz = z - rp.p.y;
                        if (dx * dx + dz * dz < maxR * maxR)
                            anyLevelledInReach = true;
                    }
                }
            }
        }

        if (!anyLevelledInReach && float.IsPositiveInfinity(lowestCut))
            return 0f;

        // Asked on every hit, never cached: FarLands reads a zone's saved terrain when it comes to it.
        if (playerEdited != null && playerEdited(zx, zz))
            return 0f;

        float baseHeight = NaturalGround.UnderTheWriter(x, z, snapshot.World, memoized: false);
        float targetHeight = baseHeight;

        if (anyLevelledInReach)
        {
            RoadRules rules = snapshot.Rules;
            float flatCoreRatio = rules.FlatCoreRatio;
            float batterPerMetre = rules.BatterPerMetre;
            float batterThreshold = rules.BatterThreshold;
            float batterMaxExtra = rules.BatterMaxExtra;
            bool anyBatter = batterPerMetre > 0f && batterMaxExtra > 0f;

            double sumW = 0.0;
            double sumH = 0.0;
            float maxBlend = 0f;

            for (int gy = minCell.y; gy <= maxCell.y; gy++)
            {
                for (int gx = minCell.x; gx <= maxCell.x; gx++)
                {
                    if (!snapshot.Cells.TryGetValue(new Vector2i(gx, gy), out Cell? cell) || !cell.Levelled) continue;
                    RoadSpatialGrid.RoadPoint[] points = cell.Points;
                    for (int i = 0; i < points.Length; i++)
                    {
                        RoadSpatialGrid.RoadPoint rp = points[i];
                        if (!rp.Levelled || !view.Sees(rp.island)) continue;
                        Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
                        if (home.x != gx || home.y != gy) continue;
                        bool bounded = rp.intoLocation && snapshot.Ground.InOwnFootprint(pos, rp.location);
                        float margin = bounded ? RoadLocationEntry.InsideMargin : RoadConstants.TerrainBlendMargin;
                        if (!bounded && anyBatter)
                            margin += RoadTerrainModifier.BatterExtra(RoadTerrainModifier.BatterDivergence(rp.h, baseHeight), batterPerMetre, batterThreshold, batterMaxExtra);
                        float influenceRadius = rp.w * 0.5f + margin;
                        float dx = x - rp.p.x;
                        float dz = z - rp.p.y;
                        float distSq = dx * dx + dz * dz;
                        if (distSq >= influenceRadius * influenceRadius) continue;

                        float dist = Mathf.Sqrt(distSq);
                        float pointBlend = RoadProfile.LevelBlend(dist, rp.w, margin, flatCoreRatio);
                        if (pointBlend <= 0f) continue;
                        if (!snapshot.Ground.Allows(pos, rp.intoLocation, rp.location)) continue;

                        double weight = pointBlend * pointBlend;
                        sumW += weight;
                        sumH += weight * rp.h;
                        if (pointBlend > maxBlend) maxBlend = pointBlend;
                    }
                }
            }

            if (sumW > 0.0)
                targetHeight = baseHeight + (float)(sumH / sumW - baseHeight) * maxBlend;
        }

        if (!float.IsPositiveInfinity(lowestCut))
        {
            float locFloor = snapshot.Ground.CutFloor(pos);
            if (!float.IsPositiveInfinity(locFloor))
            {
                float walkFloor = snapshot.WalkFloors != null &&
                    snapshot.WalkFloors.TryGetValue((Mathf.RoundToInt(pos.x), Mathf.RoundToInt(pos.y)), out float wf)
                    ? wf : float.NegativeInfinity;
                float flooredCut = Mathf.Max(lowestCut, Mathf.Max(walkFloor, locFloor));
                if (flooredCut < targetHeight)
                    targetHeight = flooredCut;
            }
        }

        float delta = Mathf.Clamp(targetHeight - baseHeight, RoadConstants.TerrainDeltaMin, RoadConstants.TerrainDeltaMax);
        if (FloatBits.Abs(delta) <= RoadConstants.MinHeightDeltaThreshold)
            return 0f;

        float scale = LodFade(spacing) * (here.SeamNear ? NetworkCutoff.SeamWeight(pos, snapshot.Excluded!) : 1f);
        return scale > 0f ? delta * scale : 0f;
    }

    /// <summary>FarLands' <c>paint(x, z, spacing, mask)</c>: <paramref name="mask"/> with the road's paint over it, itself where there
    /// is none. Any thread.</summary>
    internal static uint Paint(Snapshot? snapshot, float x, float z, float spacing, uint mask, Func<int, int, bool>? playerEdited)
    {
        // Spacing <= 0 matches terrain tile queries so FarLands never caches an un-fingerprinted paint sample.
        if (!ManualRoadDraft.IsFinite(spacing) || spacing <= 0f || spacing > MaxPaintSpacing ||
            !TryGetZone(snapshot, x, z, out int zx, out int zz, out _, out Zone here) || !here.HasPaint)
            return mask;

        var pos = new Vector2(x, z);
        float capture = spacing * 0.5f;
        float searchReach = RoadProfile.PaintEdge(snapshot!.MaxRoadWidth) + capture;
        Vector2i minCell = RoadSpatialGrid.GetRoadGrid(x - searchReach, z - searchReach);
        Vector2i maxCell = RoadSpatialGrid.GetRoadGrid(x + searchReach, z + searchReach);

        // Most samples have no road near: the road is looked for first, everything else asked only where there is one.
        float strongest = 0f;
        CrossIslandReads.View view = snapshot.View;

        for (int gy = minCell.y; gy <= maxCell.y; gy++)
        {
            for (int gx = minCell.x; gx <= maxCell.x; gx++)
            {
                if (!snapshot.Cells.TryGetValue(new Vector2i(gx, gy), out Cell? cell) || !cell.Painted) continue;
                RoadSpatialGrid.RoadPoint[] points = cell.Points;
                for (int i = 0; i < points.Length; i++)
                {
                    RoadSpatialGrid.RoadPoint rp = points[i];
                    if (!rp.Painted || !view.Sees(rp.island)) continue;
                    Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
                    if (home.x != gx || home.y != gy) continue;
                    float paintEdge = RoadProfile.PaintEdge(rp.w);
                    float maxDist = paintEdge + capture;
                    float dx = x - rp.p.x;
                    float dz = z - rp.p.y;
                    float distSq = dx * dx + dz * dz;
                    if (distSq >= maxDist * maxDist) continue;

                    float effDist = Mathf.Sqrt(distSq) - capture;
                    if (effDist < 0f) effDist = 0f;
                    float strength = RoadProfile.PaintStrength(effDist, rp.w);
                    if (!(strength > strongest)) continue;

                    if (!snapshot.Ground.Allows(pos, rp.intoLocation, rp.location)) continue;

                    strongest = strength;
                    if (strongest >= 1f) break;
                }
                if (strongest >= 1f) break;
            }
            if (strongest >= 1f) break;
        }
        if (!(strongest > 0f))
            return mask;

        // Asked on every call, never kept: FarLands reads a zone's saved terrain when it comes to it.
        if (playerEdited != null && playerEdited(zx, zz))
            return mask;
        float blend = strongest * LodFade(spacing) * (here.SeamNear ? NetworkCutoff.SeamWeight(pos, snapshot.Excluded!) : 1f);
        return blend > 0f ? BlendPaved(mask, blend) : mask;
    }

    /// <summary>Zones whose FarLands road terrain or forest-clearing print was added, removed, or changed between
    /// <paramref name="previous"/> and <paramref name="current"/>, ordered nearest-first to (<paramref name="centerX"/>,
    /// <paramref name="centerZ"/>).</summary>
    internal static List<Vector2s> DiffZones(Snapshot? previous, Snapshot? current, float centerX, float centerZ)
    {
        var changed = new List<Vector2s>();
        Dictionary<Vector2s, Zone>? oldPrints = previous?.Zones;
        Dictionary<Vector2s, Zone>? newPrints = current?.Zones;

        if (newPrints != null)
        {
            foreach (var kv in newPrints)
            {
                if (oldPrints == null || !oldPrints.TryGetValue(kv.Key, out Zone had) ||
                    had.Print != kv.Value.Print || had.ClearPrint != kv.Value.ClearPrint)
                    changed.Add(kv.Key);
            }
        }
        if (oldPrints != null)
        {
            foreach (var kv in oldPrints)
            {
                if (newPrints == null || !newPrints.ContainsKey(kv.Key))
                    changed.Add(kv.Key);
            }
        }

        SortNearestFirst(changed, centerX, centerZ);
        return changed;
    }

    /// <summary>Merges unsent zones remaining in <paramref name="pending"/> from <paramref name="cursor"/> onward with
    /// <paramref name="incoming"/>, deduplicating and sorting nearest-first to (<paramref name="centerX"/>, <paramref name="centerZ"/>),
    /// so rapid consecutive network changes never drop pending <c>ZoneChanged</c> notifications.</summary>
    internal static List<Vector2s> MergeZoneChanges(List<Vector2s> pending, int cursor, List<Vector2s> incoming, float centerX, float centerZ)
    {
        if (pending.Count == 0 || cursor >= pending.Count) return incoming;
        if (incoming.Count == 0)
        {
            var remaining = pending.GetRange(cursor, pending.Count - cursor);
            SortNearestFirst(remaining, centerX, centerZ);
            return remaining;
        }
        var seen = new HashSet<Vector2s>(RoadGridComparer.Instance);
        var merged = new List<Vector2s>((pending.Count - cursor) + incoming.Count);
        for (int i = cursor; i < pending.Count; i++)
            if (seen.Add(pending[i])) merged.Add(pending[i]);
        for (int i = 0; i < incoming.Count; i++)
            if (seen.Add(incoming[i])) merged.Add(incoming[i]);
        SortNearestFirst(merged, centerX, centerZ);
        return merged;
    }

    private static void SortNearestFirst(List<Vector2s> zones, float centerX, float centerZ)
    {
        if (zones.Count <= 1) return;
        float cx = ManualRoadDraft.IsFinite(centerX) ? centerX : 0f;
        float cz = ManualRoadDraft.IsFinite(centerZ) ? centerZ : 0f;
        zones.Sort((a, b) =>
        {
            float dax = a.x * RoadConstants.ZoneSize - cx;
            float daz = a.y * RoadConstants.ZoneSize - cz;
            float dbx = b.x * RoadConstants.ZoneSize - cx;
            float dbz = b.y * RoadConstants.ZoneSize - cz;
            float da = dax * dax + daz * daz;
            float db = dbx * dbx + dbz * dbz;
            int cmp = da.CompareTo(db);
            if (cmp != 0) return cmp;
            cmp = a.x.CompareTo(b.x);
            return cmp != 0 ? cmp : a.y.CompareTo(b.y);
        });
    }

    /// <summary>Sends up to <paramref name="limit"/> queued zone invalidations to FarLands, clearing <paramref name="pending"/> when done.</summary>
    internal static int DrainZoneChanges(List<Vector2s> pending, ref int cursor, Action<int, int> notify, int limit = MaxZoneUpdatesPerFrame)
    {
        if (pending.Count == 0 || cursor >= pending.Count || limit <= 0)
        {
            pending.Clear();
            cursor = 0;
            return 0;
        }
        int sent = 0;
        while (cursor < pending.Count && sent < limit)
        {
            Vector2s z = pending[cursor++];
            notify(z.x, z.y);
            sent++;
        }
        if (cursor >= pending.Count)
        {
            pending.Clear();
            cursor = 0;
        }
        return sent;
    }

    internal static float LodFade(float spacing)
    {
        if (spacing <= PaintFadeStartSpacing) return 1f;
        if (spacing >= MaxPaintSpacing) return PaintMinLodFactor;
        float t = (spacing - PaintFadeStartSpacing) / (MaxPaintSpacing - PaintFadeStartSpacing);
        return 1f - t * (1f - PaintMinLodFactor);
    }

    internal static uint BlendPaved(uint mask, float blend)
    {
        if (blend >= 1f) return (mask & 0xFF000000u) | 0x00FF0000u;
        uint r = mask & 0xFFu;
        uint g = (mask >> 8) & 0xFFu;
        uint b = (mask >> 16) & 0xFFu;
        uint a = mask & 0xFF000000u;
        float keep = 1f - blend;
        uint nr = (uint)Mathf.Clamp(Mathf.RoundToInt(r * keep), 0, 255);
        uint ng = (uint)Mathf.Clamp(Mathf.RoundToInt(g * keep), 0, 255);
        uint nb = (uint)Mathf.Clamp(Mathf.RoundToInt(b * keep + 255f * blend), 0, 255);
        return nr | (ng << 8) | (nb << 16) | a;
    }

    private static int ClampShort(int v) => v < short.MinValue ? short.MinValue : v > short.MaxValue ? short.MaxValue : v;

    private static ulong HashFootprint(in RoadLocationProtection.Footprint f) => SplitMix64(SplitMix64(
        ((ulong)(uint)FloatBits.ToInt(f.Centre.x) << 32) | (uint)FloatBits.ToInt(f.Centre.y)) ^ (uint)FloatBits.ToInt(f.Radius));

    private static ulong HashPoint(in RoadSpatialGrid.RoadPoint rp, bool bound, bool body)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)FloatBits.ToInt(rp.p.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rp.p.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rp.w)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rp.h)) * 1099511628211UL;
            h = (h ^ (uint)rp.Kind) * 1099511628211UL;
            if (rp.intoLocation)
            {
                h = (h ^ (uint)FloatBits.ToInt(rp.savedLocation.x)) * 1099511628211UL;
                h = (h ^ (uint)FloatBits.ToInt(rp.savedLocation.y)) * 1099511628211UL;
                h = (h ^ (bound ? 1u : 0u) ^ (body ? 2u : 0u)) * 1099511628211UL;
            }
            return SplitMix64(h);
        }
    }

    private static ulong HashWalk(in StairSupport.Walk w)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Back.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Back.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Dir.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Dir.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Depth)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(w.Across)) * 1099511628211UL;
            return SplitMix64(h);
        }
    }

    private static ulong HashClearArea(Vector2 centre, float radius)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)FloatBits.ToInt(centre.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(centre.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(radius)) * 1099511628211UL;
            return SplitMix64(h);
        }
    }

    private static ulong HashPiece(int prefab, Vector3 pos, Quaternion rot, float scale)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)prefab) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(pos.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(pos.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(pos.z)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rot.x)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rot.y)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rot.z)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rot.w)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(scale)) * 1099511628211UL;
            return SplitMix64(h);
        }
    }

    private static bool SameRules(RoadRules a, RoadRules b) =>
        FloatBits.ToInt(a.FlatCoreRatio) == FloatBits.ToInt(b.FlatCoreRatio) &&
        FloatBits.ToInt(a.BatterPerMetre) == FloatBits.ToInt(b.BatterPerMetre) &&
        FloatBits.ToInt(a.BatterThreshold) == FloatBits.ToInt(b.BatterThreshold) &&
        FloatBits.ToInt(a.BatterMaxExtra) == FloatBits.ToInt(b.BatterMaxExtra);

    private static ulong HashRules(RoadRules rules)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)FloatBits.ToInt(rules.FlatCoreRatio)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rules.BatterPerMetre)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rules.BatterThreshold)) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(rules.BatterMaxExtra)) * 1099511628211UL;
            return SplitMix64(h);
        }
    }

    private static ulong HashWalkFloor(int vx, int vz, float floor)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (uint)vx) * 1099511628211UL;
            h = (h ^ (uint)vz) * 1099511628211UL;
            h = (h ^ (uint)FloatBits.ToInt(floor)) * 1099511628211UL;
            return SplitMix64(h);
        }
    }

    private static uint FinalizeZonePrint(ulong sum, uint count, uint seamMask, bool locationsKnown)
    {
        ulong h = SplitMix64(sum ^ ((ulong)count << 32) ^ ((ulong)seamMask << 8) ^ (locationsKnown ? 1ul << 24 : 0ul) ^ PrintFormatVersion);
        uint folded = (uint)(h ^ (h >> 32));
        return folded == 0u ? 1u : folded;
    }

    private static ulong MixZoneContribution(int zx, int zz, uint zonePrint)
    {
        ulong coord = ((ulong)(uint)(zx & 0xFFFF) << 48) | ((ulong)(uint)(zz & 0xFFFF) << 32) | zonePrint;
        return SplitMix64(coord);
    }

    private static ulong SplitMix64(ulong x)
    {
        unchecked
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }
}
