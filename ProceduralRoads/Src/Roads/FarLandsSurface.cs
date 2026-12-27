using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What the optional FarLands mod draws of the roads on its distant land (<c>FarLands.FarLandsLand</c>): the road paint at a point,
/// the print of a rectangle, and which zones changed between two networks. Pure functions of a <see cref="Snapshot"/> taken on the
/// main thread, so FarLands' builder threads read no Unity object and nothing the world changes meanwhile. Who holds the snapshot
/// and speaks to FarLands is FarLandsBridge. The one owner of distant road drawing (docs/OWNERS.md).
/// A tile's paint leaves out what the terrain writer leaves out: the points it does not paint, the zones kept as they are and the
/// fade beside them, and the ground of the locations (RoadLocationProtection.MayPaint). It does not read the ground, so the
/// writer's tests of the ground's height and steepness under each texel are not made.
/// A player who joined another's world has the road points and nothing else: not the locations' places, nor the zones the host
/// keeps as they are. Their distant roads are then drawn there too, and differ from the ground there until it loads.
/// </summary>
internal static class FarLandsSurface
{
    /// <summary>The FarLands <c>FarLandsLand.ApiVersion</c> contract this integration targets.</summary>
    internal const int SupportedApiVersion = 1;

    /// <summary>Bumped whenever the FarLands road paint or fingerprint formula changes so cached FarLands tiles rebuild.</summary>
    internal const uint PrintFormatVersion = 1u;

    /// <summary>Coarsest FarLands sample spacing (metres) at which roads are painted; coarser LOD tiles return unchanged mask and print 0.</summary>
    internal const float MaxPaintSpacing = 16f;

    /// <summary>Sample spacing (metres) above which road paint fades smoothly down to <see cref="PaintMinLodFactor"/> at <see cref="MaxPaintSpacing"/>.</summary>
    internal const float PaintFadeStartSpacing = 4f;

    /// <summary>Minimum paint strength multiplier at <see cref="MaxPaintSpacing"/> so coarse distant tiles stay subtle rather than thick ribbons.</summary>
    internal const float PaintMinLodFactor = 0.25f;

    /// <summary>Maximum <c>ZoneChanged</c> notifications pushed to FarLands in a single frame (matches FarLands' per-frame cap).</summary>
    internal const int MaxZoneUpdatesPerFrame = 256;

    /// <summary>One zone some paint reaches: its print, and whether a zone kept as it is lies beside it (its paint may fade).</summary>
    internal readonly struct Zone
    {
        internal readonly uint Print;
        internal readonly bool SeamNear;
        internal Zone(uint print, bool seamNear) { Print = print; SeamNear = seamNear; }
    }

    /// <summary>One grid cell's stored points and what they add to the prints of the zones they reach. Kept from one snapshot to
    /// the next while the cell's array is the same.</summary>
    internal sealed class Cell
    {
        internal readonly RoadSpatialGrid.RoadPoint[] Points;
        /// <summary>Whether any point of it is painted and shown.</summary>
        internal readonly bool Painted;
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
        internal readonly KeyValuePair<Vector2s, (ulong sum, int count)>[] Reaches;
        /// <summary>The ready locations its points go into, each once.</summary>
        internal readonly Vector2[] Into;

        internal Cell(RoadSpatialGrid.RoadPoint[] points, bool painted, bool settled, float maxWidth, KeyValuePair<Vector2s, (ulong, int)>[] reaches, Vector2[] into)
        {
            Points = points; Painted = painted; Settled = settled; MaxWidth = maxWidth; Reaches = reaches; Into = into;
        }
    }

    /// <summary>The shown road network as the distant view reads it, never changed once made. It shares the grid's own arrays
    /// (RoadSpatialGrid.CellsNow), so it holds no second copy of the points.</summary>
    internal sealed class Snapshot
    {
        internal readonly Dictionary<Vector2s, Zone> Zones;
        internal readonly Dictionary<Vector2i, Cell> Cells;
        internal readonly CrossIslandReads.View View;
        internal readonly HashSet<Vector2s>? Excluded;
        internal readonly RoadLocationProtection.PaintGround Ground;
        internal readonly float MaxRoadWidth;

        internal Snapshot(Dictionary<Vector2s, Zone> zones, Dictionary<Vector2i, Cell> cells, CrossIslandReads.View view,
            HashSet<Vector2s>? excluded, RoadLocationProtection.PaintGround ground, float maxRoadWidth)
        {
            Zones = zones; Cells = cells; View = view; Excluded = excluded; Ground = ground; MaxRoadWidth = maxRoadWidth;
        }
    }

    /// <summary>What a snapshot of the network shown now is built from, held as it is now; null while the locations cannot be read
    /// yet (RoadLocationProtection.CapturePaintGround). Main thread; the snapshot itself (<see cref="Facts.Build"/>) is then built on
    /// any.</summary>
    internal static Facts? Capture() =>
        RoadLocationProtection.CapturePaintGround() is RoadLocationProtection.PaintGround ground
            ? new Facts(RoadSpatialGrid.CellsNow(), CrossIslandReads.Capture(), NetworkCutoff.ExcludedNow(), ground)
            : null;

    /// <summary><see cref="Capture"/>.</summary>
    internal sealed class Facts
    {
        private readonly KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>[] m_cells;
        private readonly CrossIslandReads.View m_view;
        private readonly HashSet<Vector2s>? m_excluded;
        private readonly RoadLocationProtection.PaintGround m_ground;

        internal Facts(KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>[] cells, CrossIslandReads.View view, HashSet<Vector2s>? excluded,
            RoadLocationProtection.PaintGround ground)
        {
            m_cells = cells; m_view = view; m_excluded = excluded; m_ground = ground;
        }

        internal Snapshot Build(Snapshot? previous) => FarLandsSurface.Build(m_cells, m_view, m_excluded, m_ground, previous);
    }

    /// <summary>The snapshot of the parts given, the cells whose points are <paramref name="previous"/>'s own taken from it. Any
    /// thread.</summary>
    internal static Snapshot Build(IReadOnlyCollection<KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>> cells, CrossIslandReads.View view,
        HashSet<Vector2s>? excluded, RoadLocationProtection.PaintGround ground, Snapshot? previous)
    {
        var kept = new Dictionary<Vector2i, Cell>(cells.Count, RoadGridComparer.Instance);
        var sums = new Dictionary<Vector2s, (ulong sum, int count)>(RoadGridComparer.Instance);
        float maxWidth = RoadConstants.RoadWidth;
        if (previous != null && !previous.Ground.SameFootprints(ground)) previous = null;
        foreach (var entry in cells)
        {
            if (entry.Value.Length == 0) continue;
            if (previous == null || !previous.Cells.TryGetValue(entry.Key, out Cell? cell) || !cell.Settled || !ReferenceEquals(cell.Points, entry.Value)
                || !cell.BodiesIn(ground))
                cell = ReadCell(entry.Key, entry.Value, view, ground);
            kept[entry.Key] = cell;
            if (cell.MaxWidth > maxWidth) maxWidth = cell.MaxWidth;
            foreach (var reach in cell.Reaches)
            {
                if (excluded != null && excluded.Contains(reach.Key)) continue;
                sums.TryGetValue(reach.Key, out var had);
                sums[reach.Key] = (unchecked(had.sum + reach.Value.sum), had.count + reach.Value.count);
            }
        }

        var zones = new Dictionary<Vector2s, Zone>(sums.Count, RoadGridComparer.Instance);
        foreach (var kv in sums)
        {
            uint seam = excluded != null ? NetworkCutoff.SeamZones(kv.Key, excluded) : 0u;
            zones[kv.Key] = new Zone(FinalizeZonePrint(kv.Value.sum, (uint)kv.Value.count, seam, ground.Known), seam != 0u);
        }
        return new Snapshot(zones, kept, view, excluded, ground, maxWidth);
    }

    /// <summary>How far from a point as wide as <paramref name="width"/> its paint goes at the coarsest spacing drawn.</summary>
    private static float PaintReach(float width) => RoadProfile.PaintEdge(width) + MaxPaintSpacing * 0.5f;

    private static Cell ReadCell(Vector2i at, RoadSpatialGrid.RoadPoint[] points, CrossIslandReads.View view, RoadLocationProtection.PaintGround ground)
    {
        var reaches = new Dictionary<Vector2s, (ulong sum, int count)>(RoadGridComparer.Instance);
        var into = new List<Vector2>();
        bool painted = false, settled = true;
        float maxWidth = 0f;
        foreach (RoadSpatialGrid.RoadPoint rp in points)
            if (rp.Painted && rp.w > maxWidth) maxWidth = rp.w;
        // The footprints any paint of this cell's own points can meet: each point's print holds those over its own reach.
        List<RoadLocationProtection.Footprint> footprints = ground.Near(new Vector2(at.x * RoadSpatialGrid.GridSize, at.y * RoadSpatialGrid.GridSize),
            RoadSpatialGrid.GridSize * 0.71f + PaintReach(maxWidth));
        for (int i = 0; i < points.Length; i++)
        {
            RoadSpatialGrid.RoadPoint rp = points[i];
            if (!rp.Painted) continue;
            if (!view.Sees(rp.island)) { settled = false; continue; }
            painted = true;
            bool bound = rp.intoLocation && !float.IsNaN(rp.location.x), body = bound && ground.MeasureBody(rp.location);
            if (bound && !body) settled = false;
            if (body && !into.Contains(rp.location)) into.Add(rp.location);
            // A point is stored in every cell it reaches; its own cell alone counts it.
            Vector2i home = RoadSpatialGrid.GetRoadGrid(rp.p.x, rp.p.y);
            if (home.x != at.x || home.y != at.y) continue;

            float reach = PaintReach(rp.w);
            int x0 = ClampShort(RoadConstants.ZoneIndex(rp.p.x - reach)), x1 = ClampShort(RoadConstants.ZoneIndex(rp.p.x + reach));
            int z0 = ClampShort(RoadConstants.ZoneIndex(rp.p.y - reach)), z1 = ClampShort(RoadConstants.ZoneIndex(rp.p.y + reach));
            ulong hash = HashPoint(in rp, bound, body);
            foreach (RoadLocationProtection.Footprint f in footprints)
                if ((rp.p - f.Centre).magnitude <= f.Radius + reach) hash = unchecked(hash + HashFootprint(in f));
            for (int zx = x0; zx <= x1; zx++)
                for (int zz = z0; zz <= z1; zz++)
                {
                    var zone = new Vector2s((short)zx, (short)zz);
                    reaches.TryGetValue(zone, out var had);
                    reaches[zone] = (unchecked(had.sum + hash), had.count + 1);
                }
        }
        var list = new KeyValuePair<Vector2s, (ulong, int)>[reaches.Count];
        int n = 0;
        foreach (var kv in reaches) list[n++] = kv;
        return new Cell(points, painted, settled, maxWidth, list, into.ToArray());
    }

    /// <summary>FarLands' <c>print(minX, minZ, maxX, maxZ, spacing)</c>: one number for every road the rectangle shows at that
    /// spacing, the same for the same roads in every session, 0 for none. Any thread.</summary>
    internal static uint Print(Snapshot? snapshot, float minX, float minZ, float maxX, float maxZ, float spacing)
    {
        // Forest cells query print with spacing == 0; with cleared == null, returning 0 avoids needless forest cache rebuilds.
        if (snapshot == null || snapshot.Zones.Count == 0 ||
            !ManualRoadDraft.IsFinite(spacing) || spacing <= 0f || spacing > MaxPaintSpacing ||
            !ManualRoadDraft.IsFinite(minX) || !ManualRoadDraft.IsFinite(minZ) ||
            !ManualRoadDraft.IsFinite(maxX) || !ManualRoadDraft.IsFinite(maxZ))
            return 0u;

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
                        sum = unchecked(sum + MixZoneContribution(zx, zz, zp.Print));
                        matched++;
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
                    sum = unchecked(sum + MixZoneContribution(z.x, z.y, kv.Value.Print));
                    matched++;
                }
            }
        }

        if (matched == 0) return 0u;
        ulong folded = SplitMix64(sum ^ ((ulong)(uint)matched << 32) ^ ((ulong)PrintFormatVersion << 16));
        uint result = (uint)(folded ^ (folded >> 32));
        return result == 0u ? 1u : result;
    }

    /// <summary>FarLands' <c>paint(x, z, spacing, mask)</c>: <paramref name="mask"/> with the road's paint over it, itself where there
    /// is none. Any thread.</summary>
    internal static uint Paint(Snapshot? snapshot, float x, float z, float spacing, uint mask, Func<int, int, bool>? playerEdited)
    {
        // Spacing <= 0 matches Print (which returns 0 for spacing <= 0) so FarLands never caches an un-fingerprinted paint sample.
        if (snapshot == null || snapshot.Zones.Count == 0 ||
            !ManualRoadDraft.IsFinite(x) || !ManualRoadDraft.IsFinite(z) ||
            !ManualRoadDraft.IsFinite(spacing) || spacing <= 0f || spacing > MaxPaintSpacing)
            return mask;

        int zx = RoadConstants.ZoneIndex(x);
        int zz = RoadConstants.ZoneIndex(z);
        if (zx < short.MinValue || zx > short.MaxValue || zz < short.MinValue || zz > short.MaxValue)
            return mask;

        var zone = new Vector2s((short)zx, (short)zz);
        if (!snapshot.Zones.TryGetValue(zone, out Zone here))
            return mask;

        var pos = new Vector2(x, z);
        float capture = spacing * 0.5f;
        float searchReach = RoadProfile.PaintEdge(snapshot.MaxRoadWidth) + capture;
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
                    if (!rp.Painted) continue;
                    if (!view.Sees(rp.island)) continue;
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

    /// <summary>Zones whose FarLands road print was added, removed, or changed between <paramref name="previous"/> and
    /// <paramref name="current"/>, ordered nearest-first to (<paramref name="centerX"/>, <paramref name="centerZ"/>).</summary>
    internal static List<Vector2s> DiffZones(Snapshot? previous, Snapshot? current, float centerX, float centerZ)
    {
        var changed = new List<Vector2s>();
        Dictionary<Vector2s, Zone>? oldPrints = previous?.Zones;
        Dictionary<Vector2s, Zone>? newPrints = current?.Zones;

        if (newPrints != null)
        {
            foreach (var kv in newPrints)
            {
                if (oldPrints == null || !oldPrints.TryGetValue(kv.Key, out Zone had) || had.Print != kv.Value.Print)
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
