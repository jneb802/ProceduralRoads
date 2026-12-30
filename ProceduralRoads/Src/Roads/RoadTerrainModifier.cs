using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Handles terrain height and paint modifications for roads.
/// </summary>
public static class RoadTerrainModifier
{
    /// <summary>
    /// ZDO key on a zone's terrain compiler, the stamp (<see cref="Stamp"/>): this zone's road terrain is final for network
    /// version V. Its writer saved what the roads change in it, or found they change nothing (the roads only brush the
    /// zone, or a staircase's cuts find the ground already low enough): either is the writer's verdict, so either is
    /// stamped, and an empty stamped compiler is kept as it is (the server bake keeps one it made, too). Every reader asks
    /// <see cref="CarriesCurrentRoads(Vector2s, int)"/> (a zone spawn, a compiler coming alive, the sweep, the bake and its
    /// report): a zone stamped with the current version, or with an ancestor of it and no new road point in the zone, is
    /// not written again, so the road terrain is written once per network and the player's later terrain edits in the road
    /// survive reloads. A new network, or an append with points in the zone, makes the stamp stale and the zone is written
    /// again. Explicit paths (load-time generation, road_regen_islands, road_apply) force the write and re-stamp. A write the
    /// game refused to save is never stamped.
    /// </summary>
    internal static readonly int AppliedVersionHash = "ProceduralRoads_AppliedVersion".GetStableHashCode();

    /// <summary>
    /// The version of this terrain writer: how it turns road points into heights and paint. Raised whenever a change to
    /// the writer would write a zone differently, so a later build can tell the zones an older writer wrote
    /// (<see cref="WriterVersionHash"/>).
    /// <para>1: the first release's writer.</para>
    /// <para>2: paint held to the road's own surface (its earthwork's delta, before a staircase's cut or a structure's held
    /// ground changes it), and none on a vertex standing on a face (<see cref="PaintFace"/>).</para>
    /// <para>3: raised-ridge flat-top shoulder widening (<see cref="ShoulderExtras"/>, <see cref="RoadEarthworkNoise.RidgeShoulderExtra"/>)
    /// so cobblestone and grass-cell paint stay inside the flat crest instead of spilling onto sloping embankment sides.</para>
    /// </summary>
    public const int WriterVersion = 3;

    /// <summary>ZDO key on a zone's terrain compiler: the <see cref="WriterVersion"/> that wrote it, stamped with
    /// <see cref="AppliedVersionHash"/> (<see cref="Stamp"/>); 0 on a compiler no writer of this build has stamped, and
    /// on every zone of a network a released build saved, which keeps the keys that build wrote.</summary>
    internal static readonly int WriterVersionHash = "ProceduralRoads_WriterVersion".GetStableHashCode();

    /// <summary>Whether a writer of this mod wrote this terrain compiler, whatever players did to it before or since.</summary>
    internal static bool WroteTo(ZDO compiler) => compiler.GetInt(AppliedVersionHash, 0) != 0;

    /// <summary>A zone's compiler carries the current network's roads as this writer wrote them (<see cref="AppliedVersionHash"/>):
    /// the one place a stamp is written, from <see cref="FinalizeTerrainMods"/>. Never by a client, which takes a road torn up out of the
    /// zones it owns and leaves every road still owed there to the server.</summary>
    private static void Stamp(TerrainComp terrainComp)
    {
        if (RoadNetworkGenerator.NetworkReceived) return;
        ZDO zdo = terrainComp.m_nview.GetZDO();
        zdo.Set(AppliedVersionHash, RoadSpatialGrid.RoadNetworkVersion);
        if (RoadNetworkPersistence.AllowsNetworkChanges) zdo.Set(WriterVersionHash, WriterVersion);
    }

    /// <summary>What a terrain write did.</summary>
    public enum WriteOutcome
    {
        None,
        /// <summary>Saved into the compiler and stamped.</summary>
        Written,
        /// <summary>The roads change nothing in this zone (its points only brush its edge, or a staircase's cuts find the
        /// ground low enough): stamped, nothing saved.</summary>
        NothingToWrite,
        /// <summary>The game would not save: this peer does not own the compiler.</summary>
        SaveRefused,
    }

    /// <summary>
    /// The outcome of the last write. ServerTerrainBake reads it straight after
    /// completing a compiler's queued terrain rebuild.
    /// </summary>
    public static WriteOutcome LastWriteOutcome = WriteOutcome.None;

    /// <summary>
    /// Where the terrain writer spends this peer's main-thread time: every zone write (a zone spawn, a compiler coming
    /// alive, the sweep, the bake), summed over a minute and written as one debug line when any ran (the plugin's Update asks
    /// <see cref="TakeLine"/>), as RoadRockStats does for the rock pass. Rewrites are writes of a zone already written this session for the same network: each is a full
    /// write and a heightmap rebuild. The time is the writer's own (heights, paint, save), not the game's mesh rebuild.
    /// </summary>
    internal static class WriteStats
    {
        internal static int Writes, NothingToWrite, Rewrites, MostWritesOfOneZone;
        internal static long TotalTicks, MaxTicks;
        internal static Vector2s SlowestZone;
        private static readonly Dictionary<(Vector2s zone, int version), int> s_perZone = new();
        /// <summary>How often the plugin writes the line (<see cref="TakeLine"/>), in seconds.</summary>
        internal const float Period = 60f;

        [System.Diagnostics.Conditional(DevBuild.Symbol)]
        internal static void Record(Vector2s zone, int version, long ticks, WriteOutcome outcome)
        {
            Writes++;
            if (outcome == WriteOutcome.NothingToWrite) NothingToWrite++;
            int times = s_perZone.TryGetValue((zone, version), out int t) ? t + 1 : 1;
            s_perZone[(zone, version)] = times;
            if (times > 1) Rewrites++;
            if (times > MostWritesOfOneZone) MostWritesOfOneZone = times;
            TotalTicks += ticks;
            if (ticks > MaxTicks) { MaxTicks = ticks; SlowestZone = zone; }
        }

        private static string Ms(long ticks) =>
            (ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The minute's line, when the writer ran in it, as a string; the counts start again. Null when it did not run.</summary>
        internal static string? TakeLine()
        {
            if (Writes == 0) return null;
            string line = $"[TERRAIN] writes ({Period:F0} s): {Writes} zone write(s), {NothingToWrite} with nothing to write, " +
                          $"{Rewrites} rewrite(s) of a zone already written this session (the most writes of one zone {MostWritesOfOneZone}), " +
                          $"{Ms(TotalTicks)} ms in all, the slowest {Ms(MaxTicks)} ms (zone {SlowestZone})";
            Writes = NothingToWrite = Rewrites = MostWritesOfOneZone = 0;
            TotalTicks = MaxTicks = 0;
            return line;
        }

        internal static void Reset()
        {
            s_perZone.Clear();
            Writes = NothingToWrite = Rewrites = MostWritesOfOneZone = 0;
            TotalTicks = MaxTicks = 0;
        }
    }

    /// <summary>Prefab hash of the game's terrain compiler object (one per zone).</summary>
    internal static readonly int TerrainCompilerPrefabHash = "_TerrainCompiler".GetStableHashCode();

    /// <summary>
    /// Zones whose explicit (forced) application was requested while their
    /// saved terrain compiler was not alive yet; written, stamp or no stamp,
    /// when that compiler comes alive. Cleared with the world.
    /// </summary>
    private static readonly HashSet<Vector2s> s_pendingForcedZones = new HashSet<Vector2s>();

    // Borrow the height array only during ApplyToHeightmap; never keep a second
    // terrain cache. Requests live until the compiler rebuilds or is destroyed.
    private sealed class PendingWrite
    {
        public Vector2s Zone;
        public List<RoadSpatialGrid.RoadPoint> Points = null!;
        public int Version;
        public bool Force;
    }

    private static readonly Dictionary<TerrainComp, PendingWrite> s_pendingWrites = new();
    internal static int PendingWriteCount => s_pendingWrites.Count;

    public static void OnTerrainCompilerDestroyed(TerrainComp terrainComp) => s_pendingWrites.Remove(terrainComp);

    /// <summary>
    /// Whether a loaded zone's road terrain is in place: the zone owes no road write (no road point reaches it, as the
    /// writer gathers them: a structure-only zone, a bridge's mid-span, owes no ground; one a laid walking piece stands
    /// over is written for the paint under it alone, <see cref="OwesWrite"/>, which moves no ground), or its terrain
    /// compiler is alive (the roads are queued or written when it comes alive) and no write is still pending for it. Before
    /// that the ground under a road is the ungraded ground, so anything judged against it is judged wrongly. The one
    /// question of road-write debt every reader asks (RoadRockClearing.TerrainWritten). The one owner of terrain settled,
    /// and whether the world is held (docs/OWNERS.md).
    /// </summary>
    internal static bool TerrainSettled(Vector3 zonePos)
    {
        if (RoadSpatialGrid.GetRoadPointsInZone(ZoneSystem.GetZone(zonePos)).Count == 0) return true;
        TerrainComp? terrainComp = TerrainComp.FindTerrainCompiler(zonePos);
        return terrainComp != null && !s_pendingWrites.ContainsKey(terrainComp);
    }

    /// <summary>
    /// Whether the zone gets a terrain write from the network: road points reach it (<paramref name="roadPoints"/>, the
    /// zone's as RoadSpatialGrid.GetRoadPointsInZone gathers them), or a laid walking piece of a structure stands over its
    /// ground (StructurePlans.HoldsLaidWalks), whose paint keeps the game's grass off it (<see cref="PaintUnderWalks"/>):
    /// the middle of a long flight crosses zones no road reaches. A zone written for its walks alone changes no height
    /// (<see cref="ApplyPendingTerrain"/>) and has no road edge. The one owner of which zones get a terrain write: the zone
    /// spawn, a compiler coming alive (the server bake's temporary and ghost compilers too), the sweep, the loaded zones'
    /// writes and the server bake all ask it (docs/OWNERS.md). False while generation owns the world, as every writer is.
    /// </summary>
    internal static bool OwesWrite(Vector2s zone, List<RoadSpatialGrid.RoadPoint> roadPoints) =>
        roadPoints.Count > 0 || (!RoadLifecycleManager.WorkersOwnWorld && StructurePlans.HoldsLaidWalks(zone));

    /// <summary>A zone's write as asked of it (<see cref="WriteAsked"/>, <see cref="QueueWrite"/>): owed (queued, where it was
    /// queued), or why not.</summary>
    internal enum WriteAnswer { Owed, NotOwed, Excluded, Current, NotOurs }

    /// <summary>Whether the network owes the zone a write now: it owes one at all (<see cref="OwesWrite"/>), and, unless the
    /// write is <paramref name="force"/>d (an explicit reapplication), the network leaves the zone as it is not
    /// (NetworkCutoff.Excludes) and its compiler (<paramref name="terrainComp"/>, where one is in hand) does not carry the
    /// network already (<see cref="CarriesCurrentRoads(TerrainComp)"/>). The one owner of a zone write's eligibility: every
    /// writer asks it, before it makes or claims a compiler where it asks first (the sweep, a compiler coming alive), and
    /// <see cref="QueueWrite"/> as it queues.</summary>
    internal static WriteAnswer WriteAsked(Vector2s zone, List<RoadSpatialGrid.RoadPoint>? roadPoints, TerrainComp? terrainComp, bool force)
    {
        if (roadPoints == null || !OwesWrite(zone, roadPoints)) return WriteAnswer.NotOwed;
        if (force) return WriteAnswer.Owed;
        if (NetworkCutoff.Excludes(zone)) return WriteAnswer.Excluded;
        if (terrainComp != null && CarriesCurrentRoads(terrainComp)) return WriteAnswer.Current;
        return WriteAnswer.Owed;
    }

    /// <summary>Whether a laid walk's footprint reaches the square of the zone at <paramref name="zonePos"/>, within a vertex
    /// spacing of it (<see cref="CutGatherPad"/>, as a zone gathers a staircase's cut): the zone next door holds the same
    /// border vertices, and a texel paints from its grass cell's middle half a cell toward +x/+z (<see cref="PaintUnderWalks"/>).
    /// </summary>
    internal static bool WalkReaches(Vector3 zonePos, in StairSupport.Walk walk)
    {
        var (minX, maxX, minZ, maxZ) = Bounds(walk);
        float reach = RoadConstants.HalfZoneSize + CutGatherPad;
        return maxX >= zonePos.x - reach && minX <= zonePos.x + reach && maxZ >= zonePos.z - reach && minZ <= zonePos.z + reach;
    }

    /// <summary>The axis-aligned bounds of a walk's footprint.</summary>
    private static (float minX, float maxX, float minZ, float maxZ) Bounds(in StairSupport.Walk walk)
    {
        Vector2 halfAcross = walk.Right * (walk.Across / 2f), along = walk.Dir * walk.Depth;
        Vector2 c0 = walk.Back - halfAcross, c1 = walk.Back + halfAcross, c2 = c0 + along, c3 = c1 + along;
        return (Mathf.Min(Mathf.Min(c0.x, c1.x), Mathf.Min(c2.x, c3.x)), Mathf.Max(Mathf.Max(c0.x, c1.x), Mathf.Max(c2.x, c3.x)),
            Mathf.Min(Mathf.Min(c0.y, c1.y), Mathf.Min(c2.y, c3.y)), Mathf.Max(Mathf.Max(c0.y, c1.y), Mathf.Max(c2.y, c3.y)));
    }

    /// <summary>
    /// A zone's write met <see cref="ModificationStats.UnknownGround"/> vertices a road into a location would level whose location's
    /// ground is not known: a bug under the preload-list rule (a road enters only a location on the preload list, whose ground the
    /// preload published: RoadLocationProtection.Enterable), so said as an error naming the location, the zone and the road point.
    /// Those vertices are not written; the rest of the zone is, and it is stamped: nothing waits and nothing is written
    /// again for it (a saved network that roads into a location not on the list, from an older build, says it here).
    /// </summary>
    private static void SayUnknownGround(Vector2s zone, ModificationStats stats)
    {
        if (stats.UnknownGround == 0) return;
        Vector2 at = stats.UnknownAt;
        string location = RoadLocationProtection.NearestFootprint(at, 0f, out RoadLocationProtection.Footprint f)
            ? System.FormattableString.Invariant($"{LocationPrefabLevelling.PrefabAt(f.Centre) ?? "a location"} at ({f.Centre.x:F1}, {f.Centre.y:F1})")
            : "a location";
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(System.FormattableString.Invariant(
            $"Zone {zone}: road terrain into {location} whose ground is not known: {stats.UnknownGround} vertex(es) not written, first at ({at.x:F1}, {at.y:F1}), by the road point at ({stats.UnknownRoad.x:F1}, {stats.UnknownRoad.y:F1}); a road enters only a location on the preload list"));
    }

    /// <summary>Forget every pending write and sweep record: a world unloads, or a test starts afresh.</summary>
    public static void ResetForWorld()
    {
        s_pendingForcedZones.Clear();
        s_pendingWrites.Clear();
        s_pendingTerrainReverts.Clear();
        s_swept.Clear();
        s_sweepWrites.Clear();
        WriteStats.Reset();
    }

    /// <summary>A road torn up, as a zone is owed it: which of the network's additions it was, its points there (with those of older
    /// roads it had raised), those that level ground inside a location marked (<see cref="InLocations"/>), and, where it was forced, what goes with it.</summary>
    internal sealed class TornUp
    {
        internal readonly int Addition;
        internal readonly List<RoadSpatialGrid.RoadPoint> Points;
        /// <summary>Null for one not forced: what players did stays.</summary>
        internal readonly Goes? With;
        internal TornUp(int addition, List<RoadSpatialGrid.RoadPoint> points, Goes? with) { Addition = addition; Points = points; With = with; }
    }

    /// <summary>What players had done on a road's ground in one zone when it was torn up by force, which goes with it (<see cref="GoesWith"/>):
    /// what they do while the zone waits for it stays.</summary>
    internal sealed class Goes
    {
        /// <summary>The vertices no longer as the roads written there left them, as they were then.</summary>
        internal readonly Dictionary<int, WrittenGround.Vertex> Worked = new();
        /// <summary>Where their pieces stood on ground it had raised or lowered, or on a structure of its own.</summary>
        internal readonly List<Vector3> Pieces = new();
    }

    /// <summary>By zone, the roads torn up whose ground is still to be put back there, in the order they were torn up.</summary>
    private static readonly Dictionary<Vector2s, List<TornUp>> s_pendingTerrainReverts = new();

    /// <summary>Extra reach margin (metres) added when clearing reverted road terrain to cover Valheim's half-cell grass-clear offset.</summary>
    internal const float RevertGrassClearPadding = 1.0f;

    /// <summary>Whether <paramref name="zone"/> has a pending reverted road footprint waiting to be cleared.</summary>
    internal static bool HasPendingTerrainRevert(Vector2s zone) => s_pendingTerrainReverts.ContainsKey(zone);

    /// <summary>Zones currently holding pending reverted road footprints (used by the server bake and tests).</summary>
    internal static ICollection<Vector2s> PendingTerrainRevertZones() => s_pendingTerrainReverts.Keys;

    /// <summary>Removes <paramref name="zone"/> from pending terrain reverts when no terrain compiler exists to clear.</summary>
    internal static bool ClearPendingTerrainRevert(Vector2s zone)
    {
        if (!s_pendingTerrainReverts.Remove(zone)) return false;
        if (!RoadLifecycleManager.HoldsTheNetwork) return true;
        RoadNetworkCommitLog.MarkDirty();
        RoadNetworkCommitLog.CloseOpened(new[] { zone });
        return true;
    }

    /// <summary>Snapshot of pending per-zone terrain reverts for persistence in <c>ProceduralRoads_CommitLog</c>.</summary>
    internal static List<(Vector2s Zone, List<TornUp> Roads)> ExportPendingTerrainReverts()
    {
        var list = new List<(Vector2s, List<TornUp>)>(s_pendingTerrainReverts.Count);
        foreach (var kv in s_pendingTerrainReverts) list.Add((kv.Key, new List<TornUp>(kv.Value)));
        return list;
    }

    /// <summary>Restores persisted pending per-zone terrain reverts loaded from <c>ProceduralRoads_CommitLog</c>.</summary>
    internal static void RestorePendingTerrainReverts(IReadOnlyList<(Vector2s Zone, List<TornUp> Roads)> entries)
    {
        s_pendingTerrainReverts.Clear();
        foreach (var (zone, roads) in entries) s_pendingTerrainReverts[zone] = new List<TornUp>(roads);
    }

    /// <summary>Returns whether a point with <paramref name="reach"/> intersects the 64 m square of <paramref name="zone"/>.</summary>
    private static bool PointReachesZone(Vector2 p, float reach, Vector2s zone)
    {
        Vector3 zonePos = ZoneSystem.GetZonePos(zone);
        float minX = zonePos.x - RoadConstants.HalfZoneSize, maxX = zonePos.x + RoadConstants.HalfZoneSize;
        float minZ = zonePos.z - RoadConstants.HalfZoneSize, maxZ = zonePos.z + RoadConstants.HalfZoneSize;
        float cx = p.x < minX ? minX : (p.x > maxX ? maxX : p.x);
        float cz = p.y < minZ ? minZ : (p.y > maxZ ? maxZ : p.y);
        float dx = p.x - cx, dz = p.y - cz;
        return dx * dx + dz * dz <= reach * reach;
    }

    /// <summary>Whether this peer may write a reverted terrain compiler (<see cref="TakeIfReleased"/>).</summary>
    internal static bool CanWriteRevertCompiler(ZNetView nview) => TakeIfReleased(nview);

    private static bool IsInLocalActiveArea(ZNetView nview)
    {
#if !ROADS_TESTS
        Vector3 zoneCentre = ZoneSystem.GetZonePos(ZoneSystem.GetZone(nview.transform.position));
        Vector3 refPos = ZNet.instance != null
            ? ZNet.instance.GetReferencePosition()
            : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : zoneCentre);
        return ZNetScene.InActiveArea(zoneCentre, refPos);
#else
        return s_inLocalActiveAreaForTests;
#endif
    }

#if ROADS_TESTS
    internal static bool s_inLocalActiveAreaForTests = true;
#endif

    /// <summary>The zones a road's points (<paramref name="added"/>) and the older roads' points it raised
    /// (<paramref name="raised"/>) are written in, each with those that reach it, and of <paramref name="zones"/>, the rest its
    /// structures reach, with none.</summary>
    private static Dictionary<Vector2s, List<RoadSpatialGrid.RoadPoint>> WrittenIn(IEnumerable<Vector2s>? zones,
        IReadOnlyList<CellPointEntry> added, IReadOnlyList<RaisedPointEntry> raised)
    {
        var written = new Dictionary<Vector2s, List<RoadSpatialGrid.RoadPoint>>();
        if (zones != null) foreach (Vector2s zone in zones) written[zone] = new List<RoadSpatialGrid.RoadPoint>();
        var points = new List<RoadSpatialGrid.RoadPoint>(added.Count + raised.Count);
        foreach (CellPointEntry e in added) points.Add(e.Point);
        foreach (RaisedPointEntry r in raised) points.Add(new RoadSpatialGrid.RoadPoint(r.Position, r.Width, r.NewHeight));
        var seen = new HashSet<(float x, float y, float h, float w)>();
        foreach (RoadSpatialGrid.RoadPoint pt in points)
        {
            if (!seen.Add((pt.p.x, pt.p.y, pt.h, pt.w))) continue;
            float reach = RoadSpatialGrid.ZoneReach(pt.w) + RevertGrassClearPadding;
            for (int zx = RoadConstants.ZoneIndex(pt.p.x - reach); zx <= RoadConstants.ZoneIndex(pt.p.x + reach); zx++)
                for (int zz = RoadConstants.ZoneIndex(pt.p.y - reach); zz <= RoadConstants.ZoneIndex(pt.p.y + reach); zz++)
                {
                    var zone = new Vector2s((short)zx, (short)zz);
                    if (!PointReachesZone(pt.p, reach, zone)) continue;
                    if (!written.TryGetValue(zone, out var there)) written[zone] = there = new List<RoadSpatialGrid.RoadPoint>();
                    there.Add(pt);
                }
        }
        return written;
    }

    /// <summary>Records a road torn up (the network's addition <paramref name="addition"/>) for each zone it was written in: loaded
    /// ones are put back a few a frame, the others as they load or are baked, saved with the commit log until then. A zone the
    /// network leaves as it is (NetworkCutoff.Excludes) was never written for it, and is owed nothing.</summary>
    /// <param name="with">For a forced one, what goes with it in each zone that has any.</param>
    /// <param name="inLocations">Its points that level ground inside a location (<see cref="InLocations"/>).</param>
    /// <returns>How many zones are owed it.</returns>
    internal static int RecordRevertedZones(IEnumerable<Vector2s>? zones, int addition, IReadOnlyDictionary<Vector2s, Goes>? with,
        IReadOnlyList<CellPointEntry> removedPoints, IReadOnlyList<RaisedPointEntry> restoredRaises, IReadOnlyList<Vector2> inLocations)
    {
        int added = 0;
        foreach (var written in WrittenIn(zones, removedPoints, restoredRaises))
        {
            var (zone, points) = (written.Key, written.Value);
            if (NetworkCutoff.Excludes(zone)) continue;
            // No point of it there: only what its structures changed (the paint under their walks), where any was written.
            if (points.Count == 0 && !(GroundBefore(zone, out _) is { } ground && System.Linq.Enumerable.Any(ground.At.Values, w => w.Exists(e => e.ChangedBy(addition))))) continue;
            if (!s_pendingTerrainReverts.TryGetValue(zone, out var owed)) s_pendingTerrainReverts[zone] = owed = new List<TornUp>();
            if (owed.Exists(r => r.Addition == addition)) continue;
            for (int i = 0; i < points.Count; i++)
            {
                RoadSpatialGrid.RoadPoint pt = points[i];
                pt.intoLocation = System.Linq.Enumerable.Contains(inLocations, pt.p);
                points[i] = pt;
            }
            owed.Add(new TornUp(addition, points, with != null && with.TryGetValue(zone, out Goes? goes) ? goes : null));
            added++;
        }
        if (added > 0 && RoadLifecycleManager.HoldsTheNetwork)
            RoadNetworkCommitLog.MarkDirty();
        return added;
    }

    /// <summary>The server: which of a road's points level ground inside the location it runs into. A client knows no footprint, and is told.</summary>
    internal static List<Vector2> InLocations(IReadOnlyList<CellPointEntry> points)
    {
        var inside = new List<Vector2>();
        foreach (CellPointEntry e in points)
            if (e.Point.intoLocation && RoadLocationProtection.NearestFootprint(e.Point.p, RoadLocationEntry.InsideReach(e.Point.w), out _) && !inside.Contains(e.Point.p)) inside.Add(e.Point.p);
        return inside;
    }

    /// <summary>What a zone's saved compiler holds of the ground before its roads; null for none.</summary>
    private static WrittenGround? GroundBefore(Vector2s zone, out ZDO? compiler)
    {
        List<ZDO> saved = SavedTerrainCompilers(zone);
        compiler = saved.Count == 1 ? saved[0] : null;
        return compiler != null ? WrittenGround.Read(compiler) : null;
    }

    /// <summary>
    /// What tearing the road <paramref name="addition"/> up would undo of what players did since on the ground it changed, by zone, the
    /// zones with none left out: the vertices no longer as the roads written there left them (dug, raised, levelled or painted), and
    /// the pieces that stand on ground it raised or lowered (<see cref="BuiltOn.On"/>) or on its own bridges and staircases
    /// (<see cref="BuiltOn.Structures"/>). What they did on another road's ground, where its
    /// bank only ends (<see cref="OnAnother"/>), stays and is not counted. Read from each zone's saved compiler, loaded or not and whoever owns it: a zone it was not written in holds nothing
    /// of it, and another player's edit of the last moment is not seen until it arrives. It cannot tell who or what changed
    /// ground: another mod's edit counts as a player's. The Deep North's snow grows back over paint by itself, so paint there is not counted.
    /// </summary>
    internal static Dictionary<Vector2s, Goes> GoesWith(IEnumerable<Vector2s>? zones, int addition, IReadOnlyList<CellPointEntry> added,
        IReadOnlyList<RaisedPointEntry> raised, IReadOnlyList<StructurePieceRef> structures)
    {
        var goes = new Dictionary<Vector2s, Goes>();
        foreach (Vector3 piece in BuiltOn.Structures(structures))
        {
            Vector2s zone = ZoneSystem.GetZone(piece);
            if (!goes.TryGetValue(zone, out Goes? with)) goes[zone] = with = new Goes();
            with.Pieces.Add(piece);
        }
        foreach (var written in WrittenIn(zones, added, raised))
        {
            Vector2s zone = written.Key;
            if (NetworkCutoff.Excludes(zone) || GroundBefore(zone, out ZDO? compiler) is not { } ground || WrittenGround.Saved(compiler!) is not { } now) continue;
            int width = Mathf.RoundToInt(Mathf.Sqrt(now.Length)) - 1;
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            var another = new OnAnother(written.Value, RoadSpatialGrid.GetRoadPointsInZone(zone).FindAll(p => p.addition != addition), centre, width, RoadRules.OfNetwork);
            var built = new BuiltOn(zone, centre, width, now);
            Goes its = goes.TryGetValue(zone, out Goes? on) ? on : new Goes();
            foreach (var vertexWrites in ground.At)
            {
                var (vertex, writes) = (vertexWrites.Key, vertexWrites.Value);
                int first = writes.FindIndex(e => e.ChangedBy(addition));
                if (first < 0 || vertex >= now.Length) continue;
                bool worked = !WrittenGround.Untouched(writes, first, now[vertex], height: true)
                    || !WrittenGround.Untouched(writes, first, now[vertex], height: false)
                        && !RoadBiome.SnowGrowsOverPaint(WorldGenerator.instance, VertexAt(vertex, centre, width));
                foreach (Vector3 piece in built.On(vertex, writes[first], another)) if (!its.Pieces.Contains(piece)) its.Pieces.Add(piece);
                if (worked && !another.At(vertex)) its.Worked[vertex] = now[vertex];
            }
            if (its.Worked.Count > 0 || its.Pieces.Count > 0) goes[zone] = its;
        }
        return goes;
    }

    /// <summary>Where a vertex of <see cref="Goes.Worked"/> stands.</summary>
    internal static Vector2 WorkedAt(Vector2s zone, int vertex) => VertexAt(vertex, ZoneSystem.GetZonePos(zone), (int)RoadConstants.ZoneSize);

    /// <summary>The players' pieces that stand on a zone's ground (<see cref="PlayerChanges.PiecesNear"/>), the zones beside it included, read
    /// from the objects this peer holds, loaded or not. What moves about, a cart or a boat, stands nowhere.</summary>
    private sealed class BuiltOn
    {
        private static readonly List<Vector3> None = new();
        /// <summary>How far round a piece's origin the ground bears it: half the game's widest building piece.</summary>
        private const float Reach = 2f;
        /// <summary>How high over the ground the origin of a piece that stands on it may be: half the game's tallest, and half a metre.</summary>
        private const float Height = 2.5f;
        /// <summary>By vertex, those within <see cref="Reach"/>.</summary>
        private readonly Dictionary<int, List<Vector3>> m_on = new();
        internal BuiltOn(Vector2s zone, Vector3 centre, int width, WrittenGround.Vertex[] now, List<Vector3>? but = null)
        {
            float spacing = RoadConstants.ZoneSize / width, reach = RoadConstants.HalfZoneSize + Reach;
            int round = Mathf.CeilToInt(Reach / spacing);
            foreach (Vector3 piece in PlayerChanges.PiecesNear(zone, fixedOnly: true, PlayerRoadVerifier.IsBuild))
            {
                if (FloatBits.Abs(piece.x - centre.x) > reach || FloatBits.Abs(piece.z - centre.z) > reach || but != null && but.Contains(piece)) continue;
                int x = Mathf.Clamp(Mathf.RoundToInt((piece.x - centre.x) / spacing + width / 2f), 0, width), z = Mathf.Clamp(Mathf.RoundToInt((piece.z - centre.z) / spacing + width / 2f), 0, width);
                WrittenGround.Vertex under = now[z * (width + 1) + x];
                // Where the ground is not known, it stands on it.
                if (WorldGenerator.instance is { } world && piece.y - BaseGround(piece.x, piece.z, world) - under.Level - under.Smooth > Height) continue;
                for (int row = Mathf.Max(0, z - round); row <= Mathf.Min(width, z + round); row++)
                    for (int column = Mathf.Max(0, x - round); column <= Mathf.Min(width, x + round); column++)
                    {
                        int vertex = row * (width + 1) + column;
                        if (!Beside(piece, VertexAt(vertex, centre, width))) continue;
                        if (!m_on.TryGetValue(vertex, out List<Vector3>? here)) m_on[vertex] = here = new List<Vector3>();
                        here.Add(piece);
                    }
            }
        }

        private static bool Beside(Vector3 piece, Vector2 at) => (piece.x - at.x) * (piece.x - at.x) + (piece.z - at.y) * (piece.z - at.y) <= Reach * Reach;

        /// <summary>Whether any stands on the ground at a vertex.</summary>
        internal bool Any(int vertex) => m_on.ContainsKey(vertex);

        /// <summary>Those a road's own ground bears at a vertex: where it raised or lowered ground (<paramref name="write"/>, its first there) that is
        /// not another road's.</summary>
        internal List<Vector3> On(int vertex, in WrittenGround.Entry write, OnAnother another) =>
            m_on.TryGetValue(vertex, out List<Vector3>? here) && FloatBits.Abs(write.After.Level + write.After.Smooth - write.Before.Level - write.Before.Smooth) > RoadConstants.MinHeightDeltaThreshold
                && !another.At(vertex) ? here : None;

        /// <summary>The players' pieces that stand on a road's own bridges and staircases, each once: beside one of its floors or steps
        /// (known by its size: as wide as a walk, no higher than a step), not under it.</summary>
        internal static IEnumerable<Vector3> Structures(IReadOnlyList<StructurePieceRef> pieces)
        {
            var walked = new Dictionary<Vector2i, List<(Vector3 at, float top)>>();
            var zones = new HashSet<Vector2s>();
            Vector2i Cell(Vector3 at) => new(Mathf.FloorToInt(at.x / Reach), Mathf.FloorToInt(at.z / Reach));
            foreach (StructurePieceRef piece in pieces)
            {
                if (!BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max) || max.x - min.x < 1.9f || max.z - min.z < 1.9f || max.y - min.y > 1.2f) continue;
                Vector2i cell = Cell(piece.Position);
                if (!walked.TryGetValue(cell, out var there)) walked[cell] = there = new List<(Vector3, float)>();
                there.Add((piece.Position, piece.Position.y + max.y));
                zones.Add(ZoneSystem.GetZone(piece.Position));
            }
            var on = new HashSet<Vector3>();
            foreach (Vector2s zone in zones)
                foreach (Vector3 piece in PlayerChanges.PiecesNear(zone, fixedOnly: true, PlayerRoadVerifier.IsBuild))
                {
                    if (on.Contains(piece)) continue;
                    Vector2i cell = Cell(piece);
                    for (int i = 0; i < 9 && !on.Contains(piece); i++)
                        if (walked.TryGetValue(new Vector2i(cell.x + i % 3 - 1, cell.y + i / 3 - 1), out var near)
                            && near.Exists(w => piece.y >= w.at.y && piece.y <= w.top + Height && Beside(piece, new Vector2(w.at.x, w.at.z))))
                            on.Add(piece);
                }
            return on;
        }
    }

    /// <summary>Which vertices of a zone a road's points there write (<see cref="NearRow.AnyReaches"/>, a staircase's cuts); every one
    /// for a road with no point there, whose structures alone changed it.</summary>
    private sealed class ReachedBy
    {
        private readonly Vector3 m_centre;
        private readonly int m_width;
        private readonly List<RoadSpatialGrid.RoadPoint> m_points, m_cuts;
        private readonly RoadRules m_rules;
        private FitPoints? m_fit;
        private readonly Dictionary<int, NearRow> m_rows = new();
        internal ReachedBy(List<RoadSpatialGrid.RoadPoint> points, Vector3 centre, int width, RoadRules rules)
        {
            m_centre = centre; m_width = width; m_points = points; m_cuts = points.FindAll(p => p.cutOnly); m_rules = rules;
        }
        internal bool At(int vertex)
        {
            if (m_points.Count == 0) return true;
            m_fit ??= FitPoints.Of(m_points, FillExtras(m_points, WorldGenerator.instance, m_rules), ShoulderExtras(m_points, WorldGenerator.instance));
            Vector2 v = VertexAt(vertex, m_centre, m_width);
            int row = vertex / (m_width + 1);
            if (!m_rows.TryGetValue(row, out NearRow? near)) m_rows[row] = near = new NearRow(m_fit, m_cuts, v.y, cull: true);
            return near.AnyReaches(v) || !float.IsPositiveInfinity(LowestCut(near.Cuts, v));
        }
    }

    /// <summary>Whose ground a vertex is where a road's bank ends in the ground of a road that stays: that one's, where it reaches the
    /// vertex and is the nearer, or walks over it. A player's work there is on the road that stays, whichever road is torn up.</summary>
    private sealed class OnAnother
    {
        private readonly List<RoadSpatialGrid.RoadPoint> m_road, m_staying;
        private readonly Vector3 m_centre;
        private readonly int m_width;
        private readonly ReachedBy m_reach;
        internal OnAnother(List<RoadSpatialGrid.RoadPoint> road, List<RoadSpatialGrid.RoadPoint> staying, Vector3 centre, int width, RoadRules rules)
        {
            m_road = road; m_staying = staying; m_centre = centre; m_width = width; m_reach = new ReachedBy(staying, centre, width, rules);
        }
        internal bool At(int vertex)
        {
            if (m_road.Count == 0 || m_staying.Count == 0) return false;
            Vector2 v = VertexAt(vertex, m_centre, m_width);
            float staying = Off(m_staying, v);
            return (staying <= 0f || staying < Off(m_road, v)) && m_reach.At(vertex);
        }
        /// <summary>How far off the road's edge.</summary>
        private static float Off(List<RoadSpatialGrid.RoadPoint> road, Vector2 v)
        {
            float off = float.PositiveInfinity;
            foreach (RoadSpatialGrid.RoadPoint p in road) off = Mathf.Min(off, Vector2.Distance(p.p, v) - p.w * 0.5f);
            return off;
        }
    }

    /// <summary>Where a vertex of a zone's grid stands.</summary>
    private static Vector2 VertexAt(int vertex, Vector3 centre, int width)
    {
        float spacing = RoadConstants.ZoneSize / width;
        return new Vector2(centre.x + (vertex % (width + 1) - width / 2f) * spacing, centre.z + (vertex / (width + 1) - width / 2f) * spacing);
    }

    /// <summary>
    /// Which additions of one write changed each vertex of its zone, read as if they had been written one after the other: an addition
    /// changed the ground where the roads up to it ask for another height than those before it (<see cref="RoadWrite"/>), and
    /// the paint where it paints stronger than they do (<see cref="PaintGiven"/>). Asked only where two of them reach a vertex; what one
    /// alone reaches is that one's. Paint no road's own points give (under a structure's walks, across its mouth) is every
    /// road's that reaches it, or has no point in the zone at all.
    /// </summary>
    private sealed class Shares
    {
        private sealed class Laid
        {
            /// <summary>0 for the roads before the first asked about.</summary>
            internal int Addition;
            internal List<RoadSpatialGrid.RoadPoint> Points = null!;
            internal ReachedBy Reach = null!;
            /// <summary>Every road up to it, as the writer reads them: made where two reach a vertex.</summary>
            internal ZonePoints? UpTo;
        }

        private static readonly int[] Nobody = new int[0];
        private readonly List<Laid> m_laid = new();
        private readonly List<int[]> m_known = new();
        private readonly List<RoadSpatialGrid.RoadPoint> m_points;
        private readonly TerrainContext m_context;
        private readonly RoadRules m_rules;

        /// <param name="points">Every road point of the zone; those of additions before <paramref name="additions"/>' first count as one.</param>
        internal Shares(List<RoadSpatialGrid.RoadPoint> points, IEnumerable<int> additions, TerrainContext context, RoadRules rules)
        {
            m_points = points; m_context = context; m_rules = rules;
            var asked = new List<int>(additions);
            asked.Sort();
            void Add(int addition, List<RoadSpatialGrid.RoadPoint> its) => m_laid.Add(new Laid
            {
                Addition = addition, Points = its, Reach = new ReachedBy(its, context.HeightmapPosition, context.TerrainComp.m_width, rules)
            });
            var before = points.FindAll(p => p.addition < asked[0]);
            if (before.Count > 0) Add(0, before);
            foreach (int addition in asked) Add(addition, points.FindAll(p => p.addition == addition));
        }

        /// <summary>The additions that changed a vertex from <paramref name="before"/> to <paramref name="now"/>, first to last.</summary>
        internal int[] Of(int vertex, in WrittenGround.Vertex before, in WrittenGround.Vertex now)
        {
            if (m_laid.Count == 1) return Known(m_laid[0].Addition);
            var reaching = m_laid.FindAll(r => r.Points.Count > 0 && r.Reach.At(vertex));
            var its = new List<int>();
            void Changed(int addition) { if (addition > 0 && !its.Contains(addition)) its.Add(addition); }
            Vector2 v = VertexAt(vertex, m_context.HeightmapPosition, m_context.TerrainComp.m_width);
            if (!now.HeightSavedAs(before))
            {
                bool told = reaching.Count == 1;
                if (told) Changed(reaching[0].Addition);
                else
                {
                    float ground = WriterBase(m_context, vertex), current = ground + before.Level + before.Smooth;
                    bool inside = RoadLocationProtection.Contains(v);
                    float? without = null;
                    foreach (Laid road in reaching)
                    {
                        ZonePoints upTo = road.UpTo ??= new ZonePoints(m_points.FindAll(p => p.addition <= road.Addition || road.Addition == 0 && p.addition < m_laid[1].Addition),
                            WorldGenerator.instance, m_rules);
                        float? with = RoadWrite(v, ground, current, inside, upTo.Fit, upTo.Cuts, inside ? EnteringAt(v, upTo.Entering) : NoPoints, out _, near: upTo.Near(Mathf.RoundToInt(v.y)));
                        if (with != without) { Changed(road.Addition); told = true; }
                        without = with;
                    }
                }
                if (!told) foreach (Laid road in reaching) Changed(road.Addition);
            }
            if (!now.PaintSavedAs(before))
            {
                bool told = false;
                float strongest = 0f;
                foreach (Laid road in reaching)
                {
                    float most = 0f;
                    foreach (RoadSpatialGrid.RoadPoint p in road.Points)
                        if (p.Painted) most = Mathf.Max(most, PaintGiven(p, v, m_context.VertexSpacing));
                    if (most > strongest) { strongest = most; Changed(road.Addition); told = true; }
                }
                if (!told) foreach (Laid road in m_laid) if (road.Points.Count == 0 || reaching.Contains(road)) Changed(road.Addition);
            }
            its.Sort();
            return Known(its.ToArray());
        }

        private int[] Known(params int[] its)
        {
            if (its.Length == 0) return Nobody;
            int k = m_known.FindIndex(a => WrittenGround.Same(a, its));
            if (k < 0) { k = m_known.Count; m_known.Add(its); }
            return m_known[k];
        }
    }

    /// <summary>Restores terrain under reverted road footprints in the zones loaded here, at most <paramref name="most"/> of them (the host, or a client
    /// owning the compiler), and writes the roads left there again. How many were put back or queued.</summary>
    internal static int ApplyRevertedZonesToLoaded(int most = int.MaxValue)
    {
        if (s_pendingTerrainReverts.Count == 0 || RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HasNetwork) return 0;
        var heightmaps = Heightmap.GetAllHeightmaps();
        if (heightmaps == null) return 0;
        int updated = 0;
        foreach (Heightmap heightmap in heightmaps)
        {
            if (heightmap == null || heightmap.IsDistantLod) continue;
            Vector2s zone = ZoneSystem.GetZone(heightmap.transform.position);
            if (!s_pendingTerrainReverts.ContainsKey(zone)) continue;
            TerrainComp? tc = TerrainComp.FindTerrainCompiler(heightmap.transform.position);
            if (tc == null || tc.m_nview == null || !tc.m_nview.IsValid()) continue;
            if (!RoadLifecycleManager.HoldsTheNetwork
                && tc.m_nview.GetZDO() is { } tcZdo
                && tcZdo.GetInt(AppliedVersionHash, 0) == RoadSpatialGrid.RoadNetworkVersion)
            {
                ClearPendingTerrainRevert(zone);
                continue;
            }
            if (!CanWriteRevertCompiler(tc.m_nview)) continue;
            // Its write is on its way: the zone is put back as its heightmap rebuilds.
            if (s_pendingWrites.TryGetValue(tc, out PendingWrite? queued) && queued.Version == RoadSpatialGrid.RoadNetworkVersion) continue;
            PutRevertedZoneBack(zone, heightmap, tc);
            if (++updated >= most) break;
        }
        return updated;
    }

    /// <summary>
    /// Puts back the ground of a road torn up in one zone: where roads or walks are left there, with their write (<see cref="QueueWrite"/>,
    /// <see cref="ApplyPendingTerrain"/>: the footprint cleared and written again from the roads left, in one go, and nothing else of the
    /// zone touched), else here. The zone stays owed it until it is done and saved, so it never says it carries the network before.
    /// </summary>
    private static void PutRevertedZoneBack(Vector2s zone, Heightmap heightmap, TerrainComp terrainComp)
    {
        List<RoadSpatialGrid.RoadPoint> remaining = RoadSpatialGrid.GetRoadPointsInZone(zone);
        if (OwesWrite(zone, remaining))
        {
            QueueWrite(zone, remaining, heightmap, terrainComp, force: false);
            return;
        }
        ZDO zdo = terrainComp.m_nview.GetZDO();
        WrittenGround? ground = WrittenGround.Read(zdo);
        bool clearedAny = ground != null && TakeOut(zone, terrainComp, ground, remaining, null, RoadRules.OfNetwork);
        if (clearedAny && !SaveTerrain(terrainComp)) return;
        if (clearedAny) ground!.Save(zdo);
        Stamp(terrainComp);
        LastWriteOutcome = clearedAny ? WriteOutcome.Written : WriteOutcome.NothingToWrite;
        ClearPendingTerrainRevert(zone);
        if (clearedAny) heightmap.Poke(1);
    }

    /// <summary>
    /// The roads torn up in this zone (<see cref="s_pendingTerrainReverts"/>) taken out of its ground: each vertex one of them changed is
    /// again as it was before that road was written (<see cref="WrittenGround"/>), a player's digging then included, and gets
    /// what the roads left there laid in the same write or since. No other vertex is touched, nor one a player changed since, nor the height
    /// of one built on since (but for what goes with a forced one, <see cref="TornUp.With"/>). A player's work on the ground of a road that stays (<see cref="OnAnother"/>) is kept,
    /// forced or not, as deep or high as it was over the ground as it is without the road, and as painted. A zone never written for the road holds nothing of it. Whether anything changed.
    /// </summary>
    /// <param name="context">The write the zone is in; null where no road is left in the zone.</param>
    private static bool TakeOut(Vector2s zone, TerrainComp terrainComp, WrittenGround ground, List<RoadSpatialGrid.RoadPoint> left,
        TerrainContext? context, RoadRules rules)
    {
        if (!s_pendingTerrainReverts.TryGetValue(zone, out List<TornUp>? owed)) return false;
        bool any = false;
        WrittenGround.Vertex[] start = WrittenGround.Now(terrainComp);
        List<StairSupport.Walk>? laidWalks = context != null && !RoadLifecycleManager.WorkersOwnWorld
            ? StructurePlans.LaidWalksNear(zone) : null;
        bool survivingWalks = laidWalks is { Count: > 0 };
        foreach (TornUp road in owed)
        {
            WrittenGround.Vertex[] now = WrittenGround.Now(terrainComp);
            var reached = new ReachedBy(road.Points, terrainComp.m_hmap.transform.position, terrainComp.m_width, rules);
            // By the append the ground had before, where a road left was written over it: its height, its paint.
            var again = new Dictionary<int, (bool[] height, bool[] paint)>();
            var rewritten = new List<(int vertex, WrittenGround.Entry was, int to)>();
            var emptied = new List<int>();
            var another = new OnAnother(road.Points, left, terrainComp.m_hmap.transform.position, terrainComp.m_width, rules);
            var kept = new List<(int vertex, float level, float smooth, bool painted, Color paint)>();
            var built = new BuiltOn(zone, terrainComp.m_hmap.transform.position, terrainComp.m_width, now, road.With?.Pieces);
            // A client knows no location's footprint, so not where the roads that stay may be laid again in one: ground a road into
            // a location changed there it leaves to the server, with what is remembered of it.
            var into = RoadNetworkGenerator.NetworkReceived ? road.Points.FindAll(p => p.intoLocation) : NoPoints;
            bool InALocation(int vertex)
            {
                Vector2 v = into.Count > 0 ? VertexAt(vertex, terrainComp.m_hmap.transform.position, terrainComp.m_width) : default;
                return into.Exists(p => Vector2.Distance(p.p, v) <= RoadLocationEntry.InsideReach(p.w));
            }
            foreach (var vertexWrites in ground.At)
            {
                var (vertex, writes) = (vertexWrites.Key, vertexWrites.Value);
                int first = writes.FindIndex(e => e.ChangedBy(road.Addition));
                bool its = first >= 0;
                // It changed nothing here itself, but a later road's bank met its own: that one is laid again without it.
                if (!its) first = road.Points.Count > 0 ? writes.FindIndex(e => e.ChangedByOneAfter(road.Addition)) : -1;
                if (first < 0 || vertex >= now.Length || !(its || reached.At(vertex)) || InALocation(vertex)) continue;
                WrittenGround.Entry was = writes[first];
                bool height = WrittenGround.Untouched(writes, first, now[vertex], height: true);
                bool paint = WrittenGround.Untouched(writes, first, now[vertex], height: false);
                // Not its ground: a player's work there stays, and the road it is on as it is.
                if (!its && !(height && paint && !built.Any(vertex))) continue;
                if (!(height && paint) && another.At(vertex))
                {
                    var (level, smooth) = WrittenGround.Work(writes, first, now[vertex]);
                    kept.Add((vertex, level, smooth, !paint, now[vertex].Paint));
                    height = paint = true;
                }
                else
                {
                    if (road.With != null && road.With.Worked.TryGetValue(vertex, out WrittenGround.Vertex then))
                    {
                        height |= then.SameHeight(start[vertex]);
                        paint |= then.SamePaint(start[vertex]);
                    }
                    if (its && built.On(vertex, was, another).Count > 0) height = false;
                }
                if (height)
                {
                    terrainComp.m_modifiedHeight[vertex] = was.Before.Modified;
                    terrainComp.m_levelDelta[vertex] = was.Before.Level;
                    terrainComp.m_smoothDelta[vertex] = was.Before.Smooth;
                }
                if (paint)
                {
                    terrainComp.m_modifiedPaint[vertex] = was.Before.Painted;
                    terrainComp.m_paintMask[vertex] = was.Before.Painted ? was.Before.Paint : GeneratedPaint(terrainComp, vertex);
                }
                any = true;
                bool replayBoth = !its || !was.Alone || first + 1 < writes.Count;
                if (replayBoth || (paint && survivingWalks))
                {
                    if (!again.TryGetValue(was.Past, out var over)) again[was.Past] = over = (new bool[now.Length], new bool[now.Length]);
                    over.height[vertex] |= height && replayBoth;
                    over.paint[vertex] |= paint;
                    if (height && paint && replayBoth) rewritten.Add((vertex, was, writes[writes.Count - 1].To));
                }
                writes.RemoveRange(first, writes.Count - first);
                if (writes.Count == 0) emptied.Add(vertex);
            }
            foreach (int vertex in emptied) ground.At.Remove(vertex);
            // A road that stays in the zone is laid again by its write: with no road left there is none to be on.
            if (context is not TerrainContext write) continue;
            var shares = new Dictionary<int, Shares?>();
            foreach (var over in again)
            {
                var since = left.FindAll(p => p.addition > over.Key);
                float[] deltas = left.Count == 0 ? NoHeights(write).RoadDeltas : ModifyVertexHeights(zone, left, write, rules, since, over.Value.height).RoadDeltas;
                ApplyRoadPaint(since, terrainComp, deltas, write, laidWalks ?? (IReadOnlyList<StairSupport.Walk>)System.Array.Empty<StairSupport.Walk>(), rules, over.Value.paint);
                var roads = new HashSet<int>();
                foreach (RoadSpatialGrid.RoadPoint p in since) if (p.addition > 0) roads.Add(p.addition);
                shares[over.Key] = roads.Count > 0 ? new Shares(left, roads, write, rules) : null;
            }
            now = WrittenGround.Now(terrainComp);
            foreach (var (vertex, was, to) in rewritten)
                if ((!now[vertex].HeightSavedAs(was.Before) || !now[vertex].PaintSavedAs(was.Before))
                    && shares[was.Past]?.Of(vertex, was.Before, now[vertex]) is { Length: > 0 } roads)
                    ground.Add(vertex, new WrittenGround.Entry(was.From, to, roads, was.Before, now[vertex]));
            foreach (var (vertex, level, smooth, painted, paint) in kept)
            {
                if (level != 0f || smooth != 0f)
                {
                    terrainComp.m_modifiedHeight[vertex] = true;
                    terrainComp.m_levelDelta[vertex] = Clamped(now[vertex].Level + level);
                    terrainComp.m_smoothDelta[vertex] = now[vertex].Smooth + smooth;
                }
                if (!painted) continue;
                terrainComp.m_modifiedPaint[vertex] = true;
                terrainComp.m_paintMask[vertex] = paint;
            }
        }
        return any;
    }

    /// <summary>What the game shows at a vertex without paint of its own, how much grows there included: paint laid there later keeps that.</summary>
    private static Color GeneratedPaint(TerrainComp terrainComp, int vertex) =>
        terrainComp.m_hmap.m_buildData is { } build && vertex < build.m_baseMask.Length ? build.m_baseMask[vertex] : default;

    /// <summary>What a write changed, remembered for the roads in it that can be torn up (<paramref name="roads"/>): each vertex as it
    /// was before (<paramref name="before"/>) and is now, and which of the roads written changed it (<see cref="Shares"/>). Where it
    /// wrote over such a road's ground for others alone, that road's entry goes on to it. True where there is something new to save.</summary>
    /// <param name="points">Every road point of the zone; <paramref name="written"/> those the write was for.</param>
    private static bool Remember(WrittenGround ground, WrittenGround.Vertex[] before, TerrainContext context,
        List<int> roads, List<RoadSpatialGrid.RoadPoint> points, List<RoadSpatialGrid.RoadPoint> written, int applied, RoadRules rules)
    {
        WrittenGround.Vertex[] now = WrittenGround.Now(context.TerrainComp);
        var theirs = written.FindAll(p => roads.Contains(p.addition));
        bool others = theirs.Count < written.Count;
        // One road alone in the write: its own entry, whatever else the network got elsewhere since the zone was last written.
        int from = RoadSpatialGrid.AppendsCarriedBy(applied) >= 0 ? applied : 0, to = RoadSpatialGrid.RoadNetworkVersion;
        if (roads.Count == 1 && !others)
        {
            from = RoadSpatialGrid.VersionBefore(roads[0]);
            if (roads[0] < RoadSpatialGrid.AppendCount) to = RoadSpatialGrid.VersionBefore(roads[0] + 1);
        }
        var reached = new ReachedBy(theirs, context.HeightmapPosition, context.TerrainComp.m_width, rules);
        int other = 0;
        foreach (RoadSpatialGrid.RoadPoint p in written) if (p.addition > other && !roads.Contains(p.addition)) other = p.addition;
        Shares? shares = null;
        if (roads.Count > 0)
        {
            int first = int.MaxValue;
            foreach (int road in roads) first = System.Math.Min(first, road);
            var asked = new HashSet<int>(roads);
            foreach (RoadSpatialGrid.RoadPoint p in written) if (p.addition > first) asked.Add(p.addition);
            shares = new Shares(others || roads.Count > 1 ? points : theirs, asked, context, rules);
        }
        bool any = false;
        for (int i = 0; i < now.Length; i++)
        {
            if (now[i].HeightSavedAs(before[i]) && now[i].PaintSavedAs(before[i])) continue;
            // One of theirs changed it, or another road's bank met one of theirs there.
            if (shares != null && shares.Of(i, before[i], now[i]) is { Length: > 0 } its && (System.Array.Exists(its, roads.Contains) || reached.At(i)))
                ground.Add(i, new WrittenGround.Entry(from, to, its, before[i], now[i]));
            else if (ground.At.TryGetValue(i, out var writes) && writes[writes.Count - 1] is var over
                && over.After.SameHeight(before[i]) && over.After.SamePaint(before[i]))
                writes[writes.Count - 1] = new WrittenGround.Entry(over.From, to, over.ChangedByOneAfter(other - 1) ? over.Roads : new List<int>(over.Roads) { other }.ToArray(), over.Before, now[i]);
            else continue;
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Safety net for zones the spawn path never wrote: a zone can have a
    /// location placed in the same spawn and then no road terrain at all while
    /// its neighbours are written, which leaves a cliff at the zone edge.
    /// Called every few seconds: a loaded zone with road points whose compiler
    /// does not carry the current network, and has no write pending, gets one
    /// queued. A compiler the game released is claimed, as
    /// OnTerrainCompilerReady does; another peer's is left for that peer. A zone is done for a network version once it
    /// carries it (a write that found nothing to write is stamped too, <see cref="AppliedVersionHash"/>), or after
    /// <see cref="SweepWrites"/> writes that left it unstamped, so a write dropped on its way (its owner changed at the
    /// rebuild) is queued again, and none loops.
    /// </summary>
    private static readonly HashSet<(Vector2s zone, int version)> s_swept = new();
    private static readonly Dictionary<(Vector2s zone, int version), int> s_sweepWrites = new();
    private const int SweepWrites = 3;

    public static int SweepUnstamped()
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return 0;
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (version == 0) return 0;
        var heightmaps = Heightmap.GetAllHeightmaps();
        if (heightmaps == null) return 0;
        int queued = 0;
        foreach (var heightmap in heightmaps)
        {
            if (heightmap == null) continue;
            Vector2s zoneID = ZoneSystem.GetZone(heightmap.transform.position);
            if (s_swept.Contains((zoneID, version))) continue;
            var roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zoneID);
            // Explored before this network: no compiler made or claimed, nothing written.
            if (WriteAsked(zoneID, roadPoints, null, force: false) != WriteAnswer.Owed) { s_swept.Add((zoneID, version)); continue; }
            TerrainComp? terrainComp = TerrainComp.FindTerrainCompiler(heightmap.transform.position);
            if (terrainComp == null)
            {
                if (HasSavedTerrainCompiler(zoneID)) continue;   // its Awake writes it; look again next sweep
                terrainComp = heightmap.GetAndCreateTerrainCompiler();
                if (terrainComp == null) continue;
            }
            if (terrainComp.m_nview == null || !terrainComp.m_nview.IsValid()) continue;
            if (!TakeIfReleased(terrainComp.m_nview)) continue;   // another peer's; look again next sweep
            if (WriteAsked(zoneID, roadPoints, terrainComp, force: false) == WriteAnswer.Current) { s_swept.Add((zoneID, version)); continue; }
            if (s_pendingWrites.ContainsKey(terrainComp)) continue;
            int writes = s_sweepWrites.TryGetValue((zoneID, version), out int w) ? w + 1 : 1;
            s_sweepWrites[(zoneID, version)] = writes;
            if (writes >= SweepWrites) s_swept.Add((zoneID, version));
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Zone {zoneID}: road terrain missing after spawn, queued by the sweep");
            QueueWrite(zoneID, roadPoints, heightmap, terrainComp, force: false);
            queued++;
        }
        return queued;
    }

    /// <summary>
    /// A zone finished spawning (Full or Client mode) and owes a terrain write (<see cref="OwesWrite"/>).
    /// The game keeps one terrain compiler per zone and creates the saved
    /// one from its ZDO only after the zone is loaded, so a compiler asked
    /// for at this moment would be a second one: the two then destroy each
    /// other on every load. If the zone has a saved compiler not yet alive,
    /// leave the roads to OnTerrainCompilerReady; otherwise write them now,
    /// creating the zone's compiler if it has none.
    /// </summary>
    public static void OnZoneSpawned(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints)
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return;
        Vector3 zonePos = ZoneSystem.GetZonePos(zoneID);
        if (TerrainComp.FindTerrainCompiler(zonePos) == null && HasSavedTerrainCompiler(zoneID))
        {
            DevBuild.Say(
                $"Zone {zoneID}: saved terrain compiler not alive yet, road terrain applied when it is");
            return;
        }
        ApplyRoadTerrainMods(zoneID, roadPoints);
    }

    /// <summary>
    /// A terrain compiler came alive (created fresh, from the save, or under
    /// ghost init): if its zone has road points and it is not stamped with
    /// the current network version, write the roads into it. An unowned
    /// compiler in our area is claimed, as the game itself would shortly;
    /// one owned by another peer is theirs to write.
    /// </summary>
    public static void OnTerrainCompilerReady(TerrainComp terrainComp)
    {
        if (terrainComp == null || terrainComp.m_hmap == null || terrainComp.m_nview == null || !terrainComp.m_nview.IsValid())
            return;

        Vector2s zoneID = ZoneSystem.GetZone(terrainComp.m_hmap.transform.position);
        if (s_pendingTerrainReverts.ContainsKey(zoneID))
        {
            if (TakeIfReleased(terrainComp.m_nview))
                PutRevertedZoneBack(zoneID, terrainComp.m_hmap, terrainComp);
            return;
        }
        List<RoadSpatialGrid.RoadPoint> roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zoneID);
        // Forced only by ApplyToLoadedZones, which asks it of zones the network
        // may write; otherwise a zone explored before this network is left exactly as it is.
        bool forced = s_pendingForcedZones.Remove(zoneID);
        if (WriteAsked(zoneID, roadPoints, terrainComp, forced) != WriteAnswer.Owed)
            return;

        if (!TakeIfReleased(terrainComp.m_nview))
            return;

        QueueWrite(zoneID, roadPoints, terrainComp.m_hmap, terrainComp, forced);
    }

    /// <summary>Whether the zone's saved objects include a terrain compiler.</summary>
    public static bool HasSavedTerrainCompiler(Vector2s zoneID) => SavedTerrainCompilers(zoneID).Count > 0;

    /// <summary>The terrain compilers saved in a zone, as ZDOs (one, normally; two is a zone the game would fight over).</summary>
    internal static List<ZDO> SavedTerrainCompilers(Vector2s zoneID)
    {
        var zdos = new List<ZDO>();
        if (ZDOMan.instance == null) return zdos;
        // Valheim 1.0 asks callers to carry the set of sectors already visited; this is a single-zone lookup.
        ZDOMan.instance.FindObjects(zoneID, zdos, new HashSet<ZoneSystem.SectorIndex>());
        zdos.RemoveAll(zdo => zdo.GetPrefab() != TerrainCompilerPrefabHash);
        return zdos;
    }

    /// <summary>
    /// Apply terrain mods for road points in a zone. A zone whose terrain
    /// compiler already carries the current network version is left alone (see
    /// AppliedVersionHash); ApplyRoadTerrainModsWithContext forces the write.
    /// </summary>
    public static void ApplyRoadTerrainMods(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints)
    {
        // Before the compiler is asked for: a zone explored before this
        // network gets no compiler and no write (NetworkCutoff).
        if (RoadLifecycleManager.WorkersOwnWorld || WriteAsked(zoneID, roadPoints, null, force: false) != WriteAnswer.Owed) return;
        TerrainContext? context = GetTerrainContext(zoneID);
        if (context == null)
            return;

        if (QueueWrite(zoneID, roadPoints, context.Value.Heightmap, context.Value.TerrainComp, force: false) == WriteAnswer.Current)
            DevBuild.Say(
                $"Zone {zoneID}: terrain already carries road network version {RoadSpatialGrid.RoadNetworkVersion}, skipping");
    }

    /// <summary>
    /// Whether the zone's terrain compiler is stamped with the current road
    /// network version, i.e. its terrain already carries these roads.
    /// </summary>
    public static bool CarriesCurrentRoads(TerrainComp terrainComp)
    {
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (version == 0)
            return false;
        ZDO? zdo = terrainComp.m_nview?.GetZDO();
        if (zdo == null) return false;
        return CarriesCurrentRoads(ZoneSystem.GetZone(terrainComp.m_hmap.transform.position),
            zdo.GetInt(AppliedVersionHash, 0));
    }

    /// <summary>Whether the compiler is ours to write: already ours, or released (unowned) on the host or inside this
    /// client's active area and now claimed. Outer-ring unowned compilers on a remote client (<c>!ZNetScene.InActiveArea</c>)
    /// are left to <see cref="ServerTerrainBake"/>; another peer's is left alone (false): it writes its own zones.</summary>
    internal static bool TakeIfReleased(ZNetView nview)
    {
        if (nview.IsOwner()) return true;
        if (nview.HasOwner()) return false;
        if (!RoadLifecycleManager.HoldsTheNetwork && !IsInLocalActiveArea(nview)) return false;
        nview.ClaimOwnership();
        return true;
    }

    // Saved compilers and live ones must agree: an append elsewhere does not
    // make this zone stale, and does not justify taking its owner or rebuilding it.
    // A zone written for its laid walks alone (OwesWrite) has no point to be pending: it carries the network it was stamped
    // with, or one of its appends that owes the zone nothing (RoadSpatialGrid.ZoneChangedSince: the zones an append's
    // structures reach); another network's stamp is stale, as a road zone's is.
    internal static bool CarriesCurrentRoads(Vector2s zone, int applied)
    {
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (version == 0 || applied == 0) return false;
        if (s_pendingTerrainReverts.ContainsKey(zone)) return false;
        if (applied == version) return true;
        if (RoadSpatialGrid.ZoneRevertedSince(zone, applied)) return false;
        List<RoadSpatialGrid.RoadPoint> points = RoadSpatialGrid.GetRoadPointsInZone(zone);
        if (points.Count > 0 || !OwesWrite(zone, points))
            return RoadSpatialGrid.PendingPoints(points, applied).Count == 0;
        return RoadSpatialGrid.AppendsCarriedBy(applied) >= 0 && !RoadSpatialGrid.ZoneChangedSince(zone, applied);
    }

    /// <summary>Write appended roads into the loaded zones at once (a staged island's publish): zones that
    /// carry the network and those it leaves as they are (NetworkCutoff.Excludes) are left alone, and each other gets only what
    /// it does not carry yet (OnTerrainCompilerReady).</summary>
    public static void ApplyAdditionsToLoadedZones()
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return;
        foreach (var heightmap in Heightmap.GetAllHeightmaps())
        {
            if (heightmap == null) continue;
            ApplyAdditionsTo(ZoneSystem.GetZone(heightmap.transform.position), TerrainComp.FindTerrainCompiler(heightmap.transform.position));
        }
    }

    /// <summary><see cref="ApplyAdditionsToLoadedZones"/> of the one loaded zone <paramref name="zone"/>, whose terrain compiler is
    /// <paramref name="compiler"/> (null: it has none).</summary>
    internal static void ApplyAdditionsTo(Vector2s zone, TerrainComp? compiler)
    {
        var points = RoadSpatialGrid.GetRoadPointsInZone(zone);
        if (!OwesWrite(zone, points)) return;
        if (compiler != null) OnTerrainCompilerReady(compiler);
        else OnZoneSpawned(zone, points);
    }

    /// <summary>
    /// Queue the current network's terrain for every loaded zone that owes a write (<see cref="OwesWrite"/>), whether or not the zone already
    /// carries it: zones generated before the network existed (around the player's login position on a fresh world) get
    /// their roads here; zones generated later get them as they spawn. Height deltas are computed from the location-shaped
    /// height, so writing them again does not accumulate; paint is blended toward the paved colour each time. A zone the
    /// network leaves as it is (NetworkCutoff.Excludes) is not written, whoever asks (the load, road_generate,
    /// road_regen_islands).
    /// </summary>
    public static int ApplyToLoadedZones()
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return 0;
        var heightmaps = Heightmap.GetAllHeightmaps();
        int zonesWithRoads = 0;
        if (heightmaps == null)
            return 0;

        foreach (var heightmap in heightmaps)
        {
            if (heightmap == null) continue;

            Vector2s zoneID = ZoneSystem.GetZone(heightmap.transform.position);
            var roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zoneID);
            if (WriteAsked(zoneID, roadPoints, null, force: false) != WriteAnswer.Owed) continue;

            bool existed = TerrainComp.FindTerrainCompiler(heightmap.transform.position) != null;
            if (!existed && HasSavedTerrainCompiler(zoneID))
            {
                // Same as OnZoneSpawned: asking for a compiler now would make a
                // second one; the saved one gets this write when it comes alive.
                s_pendingForcedZones.Add(zoneID);
                DevBuild.Say(
                    $"Zone {zoneID}: saved terrain compiler not alive yet, road terrain applied when it is");
                zonesWithRoads++;
                continue;
            }
            TerrainComp terrainComp = heightmap.GetAndCreateTerrainCompiler();
            if (terrainComp == null || !terrainComp.m_nview.IsOwner()) continue;

            // OnTerrainCompilerReady can already have handled a newly created
            // compiler (a queued request otherwise coalesces below).
            if (!existed && CarriesCurrentRoads(terrainComp))
            {
                zonesWithRoads++;
                continue;
            }

            ApplyRoadTerrainModsWithContext(zoneID, roadPoints, heightmap, terrainComp);
            zonesWithRoads++;
        }
        return zonesWithRoads;
    }

    /// <summary>
    /// Public entry point for applying road terrain mods to a specific zone.
    /// Explicit reapplication: queues a write on the next terrain rebuild,
    /// even for an already-stamped zone.
    /// </summary>
    public static void ApplyRoadTerrainModsWithContext(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints,
        Heightmap heightmap, TerrainComp terrainComp)
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return;
        QueueWrite(zoneID, roadPoints, heightmap, terrainComp, force: true);
    }

    /// <summary>Queues the network's write of the zone for its compiler's next rebuild (<see cref="ApplyPendingTerrain"/>), where it is
    /// owed (<see cref="WriteAsked"/>: not left as it is, not already carried, unless <paramref name="force"/>d) and the compiler is
    /// ours. Whether it was queued (<see cref="WriteAnswer.Owed"/>), or why not.</summary>
    private static WriteAnswer QueueWrite(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints,
        Heightmap heightmap, TerrainComp terrainComp, bool force)
    {
        if (heightmap == null || terrainComp == null || terrainComp.m_nview == null || !terrainComp.m_nview.IsValid() || !terrainComp.m_nview.IsOwner())
            return WriteAnswer.NotOurs;
        if (WriteAsked(zoneID, roadPoints, terrainComp, force) is not WriteAnswer.Owed and var refused) return refused;

        // Multiple requests before the late pass coalesce, preserving an explicit
        // reapplication even if a normal zone-load request follows it.
        if (s_pendingWrites.TryGetValue(terrainComp, out var previous) &&
            previous.Version == RoadSpatialGrid.RoadNetworkVersion)
            force |= previous.Force;
        s_pendingWrites[terrainComp] = new PendingWrite
        {
            Zone = zoneID, Points = roadPoints, Version = RoadSpatialGrid.RoadNetworkVersion, Force = force
        };
        // Rebuild after this spawn finishes placing its location modifiers. An
        // immediate rebuild from TerrainComp.Awake can be too early in a spawn.
        heightmap.Poke(1);
        return WriteAnswer.Owed;
    }

    private static int s_wroteLoaded = -1;
    /// <summary>A loaded zone's terrain was written this frame (TerrainComp_Patch; not one the bake writes on terrain of its own).</summary>
    internal static void NoteLoadedZoneWritten() => s_wroteLoaded = Time.frameCount;
    /// <summary>Whether a zone loaded here was written this frame or the one before (<see cref="ApplyPendingTerrain"/>): the game
    /// rebuilds its mesh and the grass round the player with it, and the work that can wait leaves those frames to it.</summary>
    internal static bool WroteLoadedZone => s_wroteLoaded >= 0 && Time.frameCount - s_wroteLoaded is 0 or 1;

    /// <summary>
    /// Prefix of vanilla TerrainComp.ApplyToHeightmap. These heights already
    /// include location modifiers but not this compiler's deltas. Computing
    /// against WorldGenerator here would apply the location's shaping twice.
    /// Whether it wrote.
    /// </summary>
    /// <summary>Highest road addition index carried by a terrain compiler carrying <paramref name="appliedVersion"/>.
    /// When a zone's stamped version was itself just reverted, <see cref="RoadSpatialGrid.AppendsCarriedBy"/> no longer
    /// knows it (<c>-1</c>); recovering the ceiling from the zone's owed <see cref="TornUp"/> records ensures client-side
    /// <see cref="TakeOut"/> still sees and replays surviving earlier roads (such as the base network at addition 0).</summary>
    internal static int CarriedAdditionsForWrite(int appliedVersion, Vector2s zone, bool tornUp)
    {
        int carried = RoadSpatialGrid.AppendsCarriedBy(appliedVersion);
        if (carried < 0 && tornUp && appliedVersion != 0
            && s_pendingTerrainReverts.TryGetValue(zone, out List<TornUp>? owedReverts))
        {
            foreach (TornUp t in owedReverts)
                if (t.Addition > carried) carried = t.Addition;
        }
        return carried;
    }

    public static bool ApplyPendingTerrain(TerrainComp terrainComp, Heightmap heightmap, List<float> heights, RoadRules rules)
    {
        if (!s_pendingWrites.TryGetValue(terrainComp, out var request))
            return false;
        s_pendingWrites.Remove(terrainComp);
        // Ownership can change between queueing and rebuilding: the game
        // releases objects outside the player's active area, and a zone at the
        // ring's edge (or just after a teleport) can be released before its
        // heightmap rebuilds. OnTerrainCompilerReady fires once, so a write
        // dropped here as "not owner" was never asked for again and the road
        // ended in a cliff at the zone edge. A released (unowned) compiler is
        // claimed, as OnTerrainCompilerReady does. Another peer's is still
        // left alone and the request dropped: that peer writes its own zones,
        // and if the compiler comes back to us unwritten the sweep queues it.
        if (request.Version == RoadSpatialGrid.RoadNetworkVersion && terrainComp.m_hmap == heightmap &&
            terrainComp.m_nview != null && terrainComp.m_nview.IsValid())
            TakeIfReleased(terrainComp.m_nview);
        // The network can change between requesting and rebuilding.
        if (request.Version != RoadSpatialGrid.RoadNetworkVersion ||
            terrainComp.m_hmap != heightmap || terrainComp.m_nview == null ||
            !terrainComp.m_nview.IsValid() || !terrainComp.m_nview.IsOwner() ||
            (!request.Force && (NetworkCutoff.Excludes(request.Zone) || CarriesCurrentRoads(terrainComp))))
            return false;

        int gridSize = terrainComp.m_width + 1;
        int count = gridSize * gridSize;
        if (heights == null || heights.Count != count || terrainComp.m_levelDelta == null ||
            terrainComp.m_levelDelta.Length != count)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                $"Zone {request.Zone}: road terrain not written: height arrays do not match the compiler grid");
            return false;
        }
        for (int i = 0; i < count; i++)
            if (float.IsNaN(heights[i]) || float.IsInfinity(heights[i]))
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                    $"Zone {request.Zone}: road terrain not written: non-finite baseline height");
                return false;
            }

        long started = DevBuild.Began;
        var context = new TerrainContext
        {
            Heightmap = heightmap, TerrainComp = terrainComp,
            HeightmapPosition = heightmap.transform.position,
            GridSize = gridSize, VertexSpacing = RoadConstants.ZoneSize / terrainComp.m_width,
            PreCompilerHeights = heights
        };
        context.Placed = PlacedGround(context);
        // A compiler carrying an ancestor needs only the new road footprint.
        // Old roads in this same zone may contain player edits: never replay them.
        ZDO zdo = terrainComp.m_nview.GetZDO();
        int applied = zdo.GetInt(AppliedVersionHash, 0);
        bool tornUp = s_pendingTerrainReverts.ContainsKey(request.Zone);
        // A client only takes out a road torn up, among the roads the zone carries: one not written there yet is the server's to lay.
        // When the zone's stamped version was itself just reverted, AppendsCarriedBy(applied) returns -1; recover the carried addition
        // ceiling from the zone's owed reverts so TakeOut replays surviving earlier roads (such as the base network at addition 0).
        int carried = CarriedAdditionsForWrite(applied, request.Zone, tornUp);
        List<RoadSpatialGrid.RoadPoint> points = !RoadNetworkGenerator.NetworkReceived ? request.Points
            : request.Points.FindAll(p => p.addition <= carried);
        var pending = RoadNetworkGenerator.NetworkReceived ? NoPoints : request.Force ? points : RoadSpatialGrid.PendingPoints(points, applied);
        WrittenGround? ground = WrittenGround.Read(zdo);
        bool cleared = tornUp && ground != null && TakeOut(request.Zone, terrainComp, ground, points, context, rules);
        // The roads in this write that can be torn up again: what it changes for them is remembered.
        List<int> tearable = RoadNetworkCommitLog.TearableSince(carried, request.Zone, pending);
        WrittenGround.Vertex[]? before = ground != null || tearable.Count > 0 ? WrittenGround.Now(terrainComp) : null;
        // The pending points say which vertices to write; every road point of the zone says to
        // what height, as a full write would: written from the new points alone, the north zone
        // of a frost cave's approach stood 0.43 m above its neighbour along their shared edge, a
        // tear.
        // A zone no road point reaches is written for the laid walks over it alone (OwesWrite): the paint under them, no
        // height and no road edge. One a road was only taken out of keeps the paint under the walks it has.
        ModificationStats stats = points.Count == 0 ? NoHeights(context)
            : ModifyVertexHeights(request.Zone, points, context,
                rules, ReferenceEquals(pending, points) || pending.Count == points.Count ? null : pending);
        stats.PaintedTexels = ApplyRoadPaint(pending, terrainComp, stats.RoadDeltas, context,
            RoadLifecycleManager.WorkersOwnWorld || cleared && pending.Count == 0 ? System.Array.Empty<StairSupport.Walk>() : StructurePlans.LaidWalksNear(request.Zone), rules) + stats.KeptPaint;
        stats.Cleared = cleared;
        bool remembered = before != null && Remember(ground ??= new WrittenGround(), before, context, tearable, points, pending, applied, rules);
        FinalizeTerrainMods(request.Zone, points, pending, stats, context);
        if (LastWriteOutcome != WriteOutcome.SaveRefused)
        {
            if (cleared || remembered) ground!.Save(zdo);
            if (tornUp) ClearPendingTerrainRevert(request.Zone);
        }
        SayUnknownGround(request.Zone, stats);
        WriteStats.Record(request.Zone, request.Version, DevBuild.Began - started, LastWriteOutcome);
        // Vanilla now applies our deltas to this very array and rebuilds its
        // collider. Do not Poke again from here: that would queue another rebuild.
        return true;
    }

    /// <summary>
    /// The bake owns a completed zone and must finish its queued write before
    /// inspecting the stamp or destroying temporary terrain. Rebuild through
    /// vanilla so ApplyPendingTerrain receives location-shaped, pre-compiler
    /// heights. Ordinary spawn hooks still defer until placement finishes.
    /// </summary>
    internal static void CompletePendingTerrain(TerrainComp compiler, Heightmap heightmap)
    {
        if (compiler == null || heightmap == null || compiler.m_hmap != heightmap ||
            !s_pendingWrites.ContainsKey(compiler))
            return;
        heightmap.Regenerate();
    }

    /// <summary>Finish a server-owned zone through the same writer as live terrain.</summary>
    internal static void BakeRoadTerrain(Vector2s zone, Heightmap heightmap, TerrainComp compiler)
    {
        if (s_pendingTerrainReverts.ContainsKey(zone))
        {
            PutRevertedZoneBack(zone, heightmap, compiler);
            CompletePendingTerrain(compiler, heightmap);
            return;
        }
        // A zone already carrying the network is not rebuilt (WriteAsked, as QueueWrite asks it).
        if (QueueWrite(zone, RoadSpatialGrid.GetRoadPointsInZone(zone), heightmap, compiler, force: false) == WriteAnswer.Current) return;
        CompletePendingTerrain(compiler, heightmap);
    }

    private struct TerrainContext
    {
        public Heightmap Heightmap;
        public TerrainComp TerrainComp;
        public Vector3 HeightmapPosition;
        public int GridSize;
        public float VertexSpacing;
        public IReadOnlyList<float> PreCompilerHeights;
        /// <summary>Per vertex, the ground a location's footprint leaves there (<see cref="PlacedLocations.GroundAt"/>); NaN
        /// outside every footprint and where it is not known. Read once per write (<see cref="PlacedGround"/>).</summary>
        public float[] Placed;
    }

    /// <summary>Each vertex's <see cref="TerrainContext.Placed"/> ground, at the writer's own vertex positions.</summary>
    private static float[] PlacedGround(TerrainContext context)
    {
        var placed = new float[context.GridSize * context.GridSize];
        for (int vz = 0; vz < context.GridSize; vz++)
            for (int vx = 0; vx < context.GridSize; vx++)
            {
                var vertex = new Vector2(
                    context.HeightmapPosition.x + (vx - context.TerrainComp.m_width / 2f) * context.VertexSpacing,
                    context.HeightmapPosition.z + (vz - context.TerrainComp.m_width / 2f) * context.VertexSpacing);
                placed[vz * context.GridSize + vx] = RoadLocationProtection.Contains(vertex) && PlacedLocations.GroundAt(vertex) is float g
                    ? g : float.NaN;
            }
        return placed;
    }

    /// <summary>
    /// The ground the terrain writer levels a vertex from, its deltas written over it: inside a location's footprint the
    /// ground the location leaves (<see cref="TerrainContext.Placed"/>), which the game draws under the compiler's deltas
    /// whatever terrain the write ran on; elsewhere, or where that is not known, the ground under the compiler. The heights a
    /// write is handed hold a location's shaping only where its objects stood when it ran (the server's bake writes before
    /// they do: there they are the natural ground). The writer's levelling (<see cref="ModifyVertexHeights"/>) and its
    /// paint's ground (<see cref="LevelledCellHeight"/>) both read this, so the paint is held to the ground the player walks on.
    /// </summary>
    private static float WriterBase(TerrainContext context, int index) =>
        context.Placed != null && !float.IsNaN(context.Placed[index])
            ? context.Placed[index]
            : context.PreCompilerHeights[index] + context.HeightmapPosition.y;

    private static TerrainContext? GetTerrainContext(Vector2s zoneID)
    {
        Heightmap? heightmap = Heightmap.FindHeightmap(ZoneSystem.GetZonePos(zoneID));
        TerrainComp? terrainComp = heightmap?.GetAndCreateTerrainCompiler();
        int gridSize = (terrainComp?.m_width ?? 0) + 1;

        if (heightmap == null || terrainComp == null || !terrainComp.m_nview.IsOwner() ||
            terrainComp.m_levelDelta == null || terrainComp.m_levelDelta.Length < gridSize * gridSize)
            return null;

        return new TerrainContext
        {
            Heightmap = heightmap,
            TerrainComp = terrainComp,
            HeightmapPosition = heightmap.transform.position,
            GridSize = gridSize,
            VertexSpacing = RoadConstants.ZoneSize / terrainComp.m_width
        };
    }

    /// <summary>The stats of a write that changes no height: no vertex checked or modified, no road delta anywhere.</summary>
    private static ModificationStats NoHeights(TerrainContext context)
    {
        var stats = new ModificationStats { RoadDeltas = new float[context.GridSize * context.GridSize] };
        for (int i = 0; i < stats.RoadDeltas.Length; i++) stats.RoadDeltas[i] = float.NaN;
        return stats;
    }

    private struct ModificationStats
    {
        public int VerticesModified;
        public int VerticesChecked;
        /// <summary>Paint texels of this zone actually written.</summary>
        public int PaintedTexels;
        /// <summary>Per vertex, the level delta the road's own earthwork asks for there, before a staircase's cut or a
        /// structure's held ground changes it; NaN where the road writes none. The road's surface, which paint is held to
        /// (<see cref="ApplyRoadPaint"/>).</summary>
        public float[] RoadDeltas;
        /// <summary>Border texels given the paint a zone left as it is holds there (<see cref="KeptGround"/>).</summary>
        public int KeptPaint;
        /// <summary>A road torn up was taken out of the ground before this write (<see cref="TakeOut"/>): saved, whatever it wrote.</summary>
        public bool Cleared;
        /// <summary>Vertices a road into a location would level whose location's ground is not known: not written, said as an error
        /// (<see cref="SayUnknownGround"/>); the first of them and the road point there.</summary>
        public int UnknownGround;
        public Vector2 UnknownAt, UnknownRoad;
    }

    /// <summary>
    /// The ground the zones left as they are (<see cref="NetworkCutoff"/>) hold, read once per zone write: each one's
    /// level and smooth deltas and paint, from its live compiler or else from its saved terrain. A zone shares its border
    /// vertices with its neighbour, each holding them in its own compiler, so the two must hold the same there. A kept
    /// zone can hold more than the generator's ground at its border (an earlier network's road, a player's digging), and a
    /// fade that started from the generator's ground there left a step along the seam, deep enough to open a hole.
    /// </summary>
    private sealed class KeptGround
    {
        private sealed class Zone
        {
            public int Width;
            public Vector3 Centre;
            public WrittenGround.Vertex[] At = null!;
        }

        private readonly Dictionary<Vector2s, Zone?> m_zones = new();

        private Zone? Of(Vector2s zone)
        {
            if (!m_zones.TryGetValue(zone, out Zone? kept)) m_zones[zone] = kept = Read(zone);
            return kept;
        }

        /// <summary>The kept zone's vertex nearest <paramref name="p"/> within its square: on the shared border, the very
        /// vertex the writing zone holds there.</summary>
        private static int Index(Zone kept, Vector2 p)
        {
            float spacing = RoadConstants.ZoneSize / kept.Width;
            int vx = Mathf.Clamp(Mathf.RoundToInt((p.x - kept.Centre.x) / spacing + kept.Width / 2f), 0, kept.Width);
            int vz = Mathf.Clamp(Mathf.RoundToInt((p.y - kept.Centre.z) / spacing + kept.Width / 2f), 0, kept.Width);
            return vz * (kept.Width + 1) + vx;
        }

        /// <summary>The change to the ground (level plus smooth) the kept zone holds nearest <paramref name="p"/>; null
        /// where it holds none, and the generator's ground is what it shows.</summary>
        public float? DeltaAt(Vector2s zone, Vector2 p)
        {
            Zone? kept = Of(zone);
            if (kept == null) return null;
            int i = Index(kept, p);
            return kept.At[i].Modified ? kept.At[i].Level + kept.At[i].Smooth : null;
        }

        /// <summary>The paint the kept zone holds nearest <paramref name="p"/>, where it holds any.</summary>
        public bool PaintAt(Vector2s zone, Vector2 p, out Color paint)
        {
            paint = default;
            Zone? kept = Of(zone);
            if (kept == null) return false;
            int i = Index(kept, p);
            if (!kept.At[i].Painted) return false;
            paint = kept.At[i].Paint;
            return true;
        }

        private static Zone? Read(Vector2s zone)
        {
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            TerrainComp? live = TerrainComp.FindTerrainCompiler(centre);
            List<ZDO> saved = SavedTerrainCompilers(zone);
            WrittenGround.Vertex[]? at = live != null && live.m_initialized && live.m_levelDelta != null && live.m_smoothDelta != null &&
                live.m_modifiedHeight != null && live.m_paintMask != null && live.m_modifiedPaint != null ? WrittenGround.Now(live)
                : saved.Count == 1 ? WrittenGround.Saved(saved[0]) : null;
            if (at == null) return null;
            return new Zone { Width = Mathf.RoundToInt(Mathf.Sqrt(at.Length)) - 1, Centre = centre, At = at };
        }
    }

    /// <summary>The one owner of what the terrain writer does: cuts, batter and the ground after a staircase's cuts (docs/OWNERS.md).</summary>
    /// <param name="only">Write only the vertices these points reach (an incremental write of
    /// appended points); null for every vertex any point reaches. Heights always come from all
    /// of <paramref name="roadPoints"/>.</param>
    /// <param name="within">Of those, only the vertices it holds true for; null for all.</param>
    private static ModificationStats ModifyVertexHeights(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints, TerrainContext context,
        RoadRules rules, List<RoadSpatialGrid.RoadPoint>? only = null, bool[]? within = null)
    {
        ModificationStats stats = new ModificationStats { RoadDeltas = new float[context.GridSize * context.GridSize] };
        for (int i = 0; i < stats.RoadDeltas.Length; i++) stats.RoadDeltas[i] = float.NaN;
        bool seamNear = NetworkCutoff.SeamNear(zoneID);
        KeptGround? keptGround = seamNear ? new KeptGround() : null;

        // The fill spread and raised-ridge flat shoulder, per road point, once per zone: they sample the
        // natural ground around the point, which the per-vertex loop cannot afford.
        float[]? fillExtra = FillExtras(roadPoints, WorldGenerator.instance, rules);
        float[]? shoulderExtra = ShoulderExtras(roadPoints, WorldGenerator.instance);
        // The zone's points laid out once for the fit at every vertex (FitPoints).
        FitPoints fit = FitPoints.Of(roadPoints, fillExtra, shoulderExtra);

        // A staircase's cuts (cut-only points): the ground within each one's
        // reach is lowered to its height where it stands higher, never raised.
        var cuts = roadPoints.FindAll(rp => rp.cutOnly);
        // A road onto a location's landing (RoadLocationEntry): the only points that level
        // the ground inside a location's footprint, their own location's alone, and there only close to them.
        var entering = Entering(roadPoints);
        FitPoints? onlyFit = only != null ? FitPoints.Of(only, FillExtras(only, WorldGenerator.instance, rules), ShoulderExtras(only, WorldGenerator.instance)) : null;
        var onlyCuts = only?.FindAll(rp => rp.cutOnly);
        var onlyEntering = only != null ? Entering(only) : null;
        // The roads the zone carries already, without those: where the ground they ask for is the same, nothing is written
        // over it, and what a player dug there stays.
        FitPoints? carried = null;
        if (only is { Count: > 0 } && within == null)
        {
            int first = int.MaxValue;
            foreach (RoadSpatialGrid.RoadPoint p in only) first = System.Math.Min(first, p.addition);
            var older = roadPoints.FindAll(p => p.addition < first);
            carried = FitPoints.Of(older, FillExtras(older, WorldGenerator.instance, rules), ShoulderExtras(older, WorldGenerator.instance));
        }

        NearRow near = NearRow.Reusable(fit, cuts, rules.CullFarPoints);
        NearRow? onlyNear = only != null ? NearRow.Reusable(onlyFit!, onlyCuts!, cull: true) : null;
        NearRow? carriedNear = carried != null ? NearRow.Reusable(carried, NoPoints, rules.CullFarPoints) : null;

        for (int vz = 0; vz < context.GridSize; vz++)
        {
            float rowZ = context.HeightmapPosition.z + (vz - context.TerrainComp.m_width / 2f) * context.VertexSpacing;
            near.Fill(rowZ);
            onlyNear?.Fill(rowZ);
            carriedNear?.Fill(rowZ);
            for (int vx = 0; vx < context.GridSize; vx++)
            {
                stats.VerticesChecked++;
                
                Vector3 vertexWorldPos = new Vector3(
                    context.HeightmapPosition.x + (vx - context.TerrainComp.m_width / 2f) * context.VertexSpacing,
                    0f,
                    rowZ);
                Vector2 vertexPos2D = new Vector2(vertexWorldPos.x, vertexWorldPos.z);
                bool inside = RoadLocationProtection.Contains(vertexPos2D);
                List<RoadSpatialGrid.RoadPoint> own = inside ? EnteringAt(vertexPos2D, entering) : NoPoints;
                // Next to a zone left as it is, the road fades in from its border (NetworkCutoff.SeamWeight), from the
                // ground that zone holds there.
                float seam = 1f;
                Vector2s kept = default;
                if (seamNear) seam = NetworkCutoff.SeamWeight(vertexPos2D, out kept);
                int index = vz * context.GridSize + vx;
                // The change to the ground the kept zone holds nearest this vertex, where it holds one (KeptGround): the
                // fade runs from it, exactly on the border they share, to what this zone would have at the end of the fade.
                float? held = null;
                if (seam < 1f)
                {
                    if (seam <= 0f && keptGround!.PaintAt(kept, vertexPos2D, out Color keptPaint))
                    {
                        context.TerrainComp.m_paintMask[index] = keptPaint;
                        context.TerrainComp.m_modifiedPaint[index] = true;
                        stats.KeptPaint++;
                    }
                    held = keptGround!.DeltaAt(kept, vertexPos2D);
                }
                // A location's footprint keeps its ground but under a road onto its landing; only on the border with a kept
                // zone is it written, where the two zones must agree.
                // And under a staircase's cuts off the ground under its pieces (CutsInside).
                bool cutsIn = inside && CutsInside(vertexPos2D, cuts);
                if (inside && own.Count == 0 && !cutsIn && !(held.HasValue && seam <= 0f)) continue;
                if (seam <= 0f && !held.HasValue)
                    continue;
                
                // Inside a location: the ground it leaves (WriterBase, the one published lookup the predictor reads too,
                // PlacedLocations.GroundAt, acquired on the main thread before this write, ApplyPendingTerrain). Where it is not
                // known, a vertex a road into the location would level is not written on the ground under the compiler in its
                // stead: a bug under the preload-list rule, said as an error (SayUnknownGround), never waited on; the
                // predictor reads it as not known too (BaseGround: NaN).
                float baseHeight = WriterBase(context, index);
                if (inside && own.Count > 0 && float.IsNaN(context.Placed[index]))
                {
                    if (stats.UnknownGround++ == 0) { stats.UnknownAt = vertexPos2D; stats.UnknownRoad = own[0].p; }
                    continue;
                }
                // A cut is never written on ground the location's is not known for (the predictor reads 0 there).
                if (cutsIn && !(held.HasValue && seam <= 0f) && float.IsNaN(context.Placed[index])) continue;
                // Off the vertices asked for the road's surface is only read, for its paint.
                bool writes = within != null && !within[index] ? false : only == null || (inside
                        ? EnteringAt(vertexPos2D, onlyEntering!) is { Count: > 0 } onlyOwn && CalculateBlendedHeight(onlyOwn, vertexPos2D, baseHeight, bounded: true).InfluencingPoints > 0
                          || (cutsIn && !float.IsPositiveInfinity(LowestCut(onlyNear!.Cuts, vertexPos2D)))
                        : onlyNear!.AnyReaches(vertexPos2D) || !float.IsPositiveInfinity(LowestCut(onlyNear.Cuts, vertexPos2D)));
                if (!writes && within == null) continue;
                // With no road point here the vertex keeps what the compiler already
                // holds (an older road's cut, a player's digging): a staircase's cut
                // added later must lower it from there, never lift it back up.
                bool modified = context.TerrainComp.m_modifiedHeight[index];
                float current = baseHeight + (modified ? context.TerrainComp.m_levelDelta[index] + context.TerrainComp.m_smoothDelta[index] : 0f);
                float? written = WrittenDelta(vertexPos2D, baseHeight, current, inside, fit, cuts, own, out BlendResult blendResult, near: near);
                if (writes && carriedNear != null && !inside && seam >= 1f && StructureGround.Held(vertexPos2D) == null && float.IsPositiveInfinity(LowestCut(near.Cuts, vertexPos2D))
                    && WrittenDelta(vertexPos2D, baseHeight, current, inside, carried!, NoPoints, NoPoints, out _, near: carriedNear) == written)
                    writes = false;
                if (writes && held is float from)
                {
                    // From the kept zone's ground to the road's (or the generator's ground, off the road): the kept zone's
                    // earthwork is walked out instead of ending in a wall. Off the road a vertex this zone already holds is
                    // left as it is (a player's digging, or this fade written before), and so is a location's footprint away
                    // from a road onto its landing, which keeps its ground: both but on the border itself.
                    if (written.HasValue || seam <= 0f || (!modified && !inside))
                    {
                        context.TerrainComp.m_levelDelta[index] = Faded(from, seam, written ?? 0f);
                        context.TerrainComp.m_smoothDelta[index] = 0f;
                        context.TerrainComp.m_modifiedHeight[index] = true;
                        stats.VerticesModified++;
                    }
                }
                else if (writes && written is float delta)
                {
                    if (seam >= 1f)
                    {
                        context.TerrainComp.m_levelDelta[index] = delta;
                        context.TerrainComp.m_smoothDelta[index] = 0f;
                    }
                    else
                    {
                        // Part of the road's change, as the full write does an absolute one: writing it
                        // again gives the same ground, however often an operator reapplies the road.
                        context.TerrainComp.m_levelDelta[index] = Faded(0f, seam, delta);
                        context.TerrainComp.m_smoothDelta[index] = Mathf.Lerp(context.TerrainComp.m_smoothDelta[index], 0f, seam);
                    }
                    context.TerrainComp.m_modifiedHeight[index] = true;
                    stats.VerticesModified++;
                }
                if (blendResult.InfluencingPoints > 0)
                {
                    // The road's change as the fade writes it, so its paint is held to the ground just written.
                    if (RoadLevelDelta(blendResult, vertexPos2D, baseHeight) is float road)
                        stats.RoadDeltas[index] = Faded(held ?? 0f, seam, road);
                }
            }
        }

        return stats;
    }

    /// <summary>A zone's points of roads planned into a location (<see cref="RoadSpatialGrid.RoadPoint.intoLocation"/>), by the location
    /// each is into (<see cref="RoadSpatialGrid.RoadPoint.location"/>, exact), and its mounds (<see cref="RoadSpatialGrid.RoadPoint.mound"/>)
    /// as one group into no location (<see cref="MoundsGroup"/>): what <see cref="EnteringAt"/> picks from. A road point whose
    /// location is not known is into none.</summary>
    private static readonly List<(Vector2 location, List<RoadSpatialGrid.RoadPoint> points)> EmptyEntering = new();

    private static List<(Vector2 location, List<RoadSpatialGrid.RoadPoint> points)> Entering(List<RoadSpatialGrid.RoadPoint> roadPoints)
    {
        List<(Vector2 location, List<RoadSpatialGrid.RoadPoint> points)>? into = null;
        List<RoadSpatialGrid.RoadPoint>? mounds = null;
        for (int i = 0; i < roadPoints.Count; i++)
        {
            RoadSpatialGrid.RoadPoint rp = roadPoints[i];
            if (rp.mound) { (mounds ??= new List<RoadSpatialGrid.RoadPoint>()).Add(rp); continue; }
            if (!rp.intoLocation || !rp.Levelled || float.IsNaN(rp.location.x) || float.IsNaN(rp.location.y)) continue;
            into ??= new List<(Vector2, List<RoadSpatialGrid.RoadPoint>)>();
            int k = -1;
            for (int j = 0; j < into.Count; j++)
            {
                Vector2 loc = into[j].location;
                if (loc.x == rp.location.x && loc.y == rp.location.y) { k = j; break; }
            }
            if (k < 0) into.Add((rp.location, new List<RoadSpatialGrid.RoadPoint> { rp }));
            else into[k].points.Add(rp);
        }
        if (mounds != null)
        {
            into ??= new List<(Vector2, List<RoadSpatialGrid.RoadPoint>)>(1);
            into.Add((MoundsGroup, mounds));
        }
        return into ?? EmptyEntering;
    }

    private static readonly List<RoadSpatialGrid.RoadPoint> NoPoints = new();

    /// <summary>The road points that may level <paramref name="vertex"/> inside a footprint: those planned into the one location
    /// whose footprint holds it alone (RoadLocationProtection.Admits), none where another location's footprint holds it too; and
    /// the mounds (a staircase end floor's walk-off fill) wherever the footprint does not keep its ground whole, the test a
    /// staircase's cut is written inside one by (<see cref="CutsInside"/>: RoadLocationProtection.CutFloor). The writer
    /// (<see cref="ModifyVertexHeights"/>) and the predictor (<see cref="FinishedGround"/>) both ask this.</summary>
    private static List<RoadSpatialGrid.RoadPoint> EnteringAt(Vector2 vertex, List<(Vector2 location, List<RoadSpatialGrid.RoadPoint> points)> into)
    {
        List<RoadSpatialGrid.RoadPoint> own = NoPoints, mounds = NoPoints;
        foreach (var (location, points) in into)
        {
            if (float.IsNaN(location.x))
            {
                if (!float.IsPositiveInfinity(RoadLocationProtection.CutFloor(vertex))) mounds = points;
            }
            else if (own.Count == 0 && RoadLocationProtection.Admits(vertex, location)) own = points;
        }
        if (mounds.Count == 0) return own;
        if (own.Count == 0) return mounds;
        var both = new List<RoadSpatialGrid.RoadPoint>(own.Count + mounds.Count);
        both.AddRange(own);
        both.AddRange(mounds);
        return both;
    }

    /// <summary>The group <see cref="Entering"/> keeps a zone's mounds in: into no location.</summary>
    private static readonly Vector2 MoundsGroup = new(float.NaN, float.NaN);

    /// <summary>The one faded change to the ground at a vertex in a seam fade (<see cref="NetworkCutoff.SeamWeight"/>
    /// <paramref name="seam"/>): from <paramref name="from"/>, the change the kept zone holds there (0 where it holds none), on
    /// the shared border, to <paramref name="to"/>, this zone's own, past the fade. Both the ground written and the road's
    /// change its paint is held to (<see cref="ModificationStats.RoadDeltas"/>) read it, so paint follows the ground.</summary>
    private static float Faded(float from, float seam, float to) => from + Mathf.Clamp01(seam) * (to - from);

    /// <summary>A level change as the game keeps it: clamped to its terrain edit limit.</summary>
    private static float Clamped(float delta) => Mathf.Clamp(delta, RoadConstants.TerrainDeltaMin, RoadConstants.TerrainDeltaMax);

    /// <summary>
    /// The delta <see cref="ModifyVertexHeights"/> writes at a vertex, null where it writes none: the road's earthwork
    /// (inside a location's footprint only that of a road onto that location's landing, <paramref name="entering"/>: <see cref="EnteringAt"/>), then a staircase's
    /// cut where it stands lower. <paramref name="current"/>: the height the vertex holds before this write, which a cut
    /// with no road point here lowers from. Where a saved structure stands, the ground it was laid on
    /// (<see cref="StructureGround.Held"/>) instead, whatever the road would make of it. Any thread: reads only its
    /// arguments and the held ground.
    /// </summary>
    private static float? WrittenDelta(Vector2 vertex, float baseHeight, float current, bool inside, FitPoints roadPoints,
        List<RoadSpatialGrid.RoadPoint> cuts, List<RoadSpatialGrid.RoadPoint> entering, out BlendResult blend,
        StairStructures.WalkFloor? walks = null, NearRow? near = null)
    {
        float? road = RoadWrite(vertex, baseHeight, current, inside, roadPoints, cuts, entering, out blend, walks, near);
        if (StructureGround.Held(vertex) is not float held) return road;
        // The road's own delta where it leaves the held ground exactly: the ground a structure was laid on by this writer.
        if (road is float same && baseHeight + same == held) return same;
        float delta = Clamped(held - baseHeight);
        return road.HasValue || Writes(delta, 0f) ? delta : null;
    }

    /// <summary>The road surface's own delta before cuts or held ground, for the writer's paint and the same surface
    /// read beyond a zone's border by <see cref="FinishedGround"/>.</summary>
    private static float? RoadLevelDelta(BlendResult blend, Vector2 vertex, float baseHeight)
    {
        if (blend.InfluencingPoints == 0) return null;
        float road = Clamped(RoadTarget(blend, vertex, baseHeight) - baseHeight);
        return Writes(road, blend.MaxBlend) ? road : null;
    }

    /// <summary>What the road points write at a vertex before any saved structure's ground is held there
    /// (<see cref="WrittenDelta"/>): inside a location's footprint only the points into that location (<paramref name="entering"/>),
    /// else the road's earthwork and a staircase's cut (<see cref="RoadDelta"/>); null where they write none.</summary>
    private static float? RoadWrite(Vector2 vertex, float baseHeight, float current, bool inside, FitPoints roadPoints,
        List<RoadSpatialGrid.RoadPoint> cuts, List<RoadSpatialGrid.RoadPoint> entering, out BlendResult blend,
        StairStructures.WalkFloor? walks = null, NearRow? near = null)
    {
        blend = default;
        if (inside && entering.Count == 0 && !CutsInside(vertex, cuts)) return null;
        return RoadDelta(vertex, baseHeight, current, inside, roadPoints, cuts, entering, out blend, walks, near);
    }

    /// <summary>
    /// A road's write before it is stored (RoadNetworkGenerator.UnderAPlannedStructure): its points as they would be stored
    /// (<paramref name="added"/>) and the stored points it raises to new heights (<paramref name="raised"/>), each zone's
    /// as the finished-ground predictor reads a road not stored yet (<see cref="PointsInZone"/>). Whether it changes
    /// a vertex (<see cref="Changes"/>) is this writer's own write there (<see cref="RoadWrite"/>, before any saved structure's
    /// ground is held) from the zone's stored points as <see cref="FinishedGround"/> reads them, with the road and without it.
    /// One caller at a time; it reads the network as it stands.
    /// </summary>
    internal sealed class Unwritten
    {
        private readonly Storing m_road;
        private readonly WorldGenerator? m_world;
        private readonly Dictionary<Vector2s, (ZonePoints without, ZonePoints with)> m_zones = new();

        internal Unwritten(List<RoadSpatialGrid.RoadPoint> added, RoadSpatialGrid.Raises raised, WorldGenerator? world,
            IEnumerable<StairRun>? runs = null, RoadStairRuns.FlightLanding? landing = null)
        {
            m_road = new Storing(added, raised, runs, landing); m_world = world;
        }

        /// <summary>Whether the road changes the ground the writer leaves at (<paramref name="x"/>, <paramref name="z"/>): its
        /// write there (<see cref="RoadWrite"/>) over the ground before roads (<see cref="BaseGround"/>) differs with the road
        /// from without it by more than a change the writer writes at all (RoadConstants.MinHeightDeltaThreshold, as
        /// <see cref="Writes"/> reads it); null where the ground before roads is not
        /// known (inside a location whose ground is not read yet) and the road writes there, with it or without it (points into
        /// that location: <see cref="EnteringAt"/>); false where neither writes there, which the writer leaves alone whatever its
        /// ground (<see cref="RoadWrite"/>).</summary>
        internal bool? Verdict(int x, int z, System.Func<int, int, float> natural, RoadRules rules)
        {
            float rise = Rise(x, z, natural, out bool unknown, rules);
            if (unknown) return null;
            return FloatBits.Abs(rise) > RoadConstants.MinHeightDeltaThreshold;
        }

        /// <summary>How far the road moves the ground the writer leaves at (<paramref name="x"/>, <paramref name="z"/>), signed (up is
        /// positive): its write there with the road less its write without it, as <see cref="Verdict"/> reads them. 0 where neither
        /// writes; <paramref name="unknown"/> where the ground before roads is not known and the road writes there (no verdict).</summary>
        internal float Rise(int x, int z, System.Func<int, int, float> natural, out bool unknown, RoadRules rules)
        {
            unknown = false;
            var v = new Vector2(x, z);
            float baseHeight = BaseGround(v, natural, out bool inside);
            Vector2s zone = ZoneSystem.GetZone(new Vector3(x, 0f, z));
            if (!m_zones.TryGetValue(zone, out var points))
                m_zones[zone] = points = (new ZonePoints(PointsInZone(zone, null), m_world, rules), new ZonePoints(PointsInZone(zone, m_road), m_world, rules));
            if (float.IsNaN(baseHeight))
            {
                unknown = inside && (EnteringAt(v, points.with.Entering).Count > 0 || EnteringAt(v, points.without.Entering).Count > 0);
                return 0f;
            }
            float Written(ZonePoints p, StairStructures.WalkFloor? walks) =>
                RoadWrite(v, baseHeight, baseHeight, inside, p.Fit, p.Cuts, inside ? EnteringAt(v, p.Entering) : NoPoints, out _, walks, p.Near(z)) ?? 0f;
            return Written(points.with, m_road.Walks) - Written(points.without, null);
        }
    }

    /// <summary>A zone's points as the writer reads them (<see cref="ModifyVertexHeights"/>): all, their fill spread, laid
    /// out for the fit (<see cref="FitPoints"/>), the cuts, those into each location. What the readers predicting the writer
    /// (<see cref="Unwritten"/>, <see cref="FinishedGround"/>) work out once per zone.</summary>
    private sealed class ZonePoints
    {
        public readonly List<RoadSpatialGrid.RoadPoint> All;
        public readonly float[]? Fill;
        public readonly float[]? Shoulder;
        public readonly FitPoints Fit;
        public readonly List<RoadSpatialGrid.RoadPoint> Cuts;
        public readonly List<(Vector2 location, List<RoadSpatialGrid.RoadPoint> points)> Entering;
        private readonly bool m_cull;
        private readonly Dictionary<int, NearRow> m_rows = new();
        /// <summary>Those that can reach the whole-metre vertices at <paramref name="z"/>. One caller at a time.</summary>
        public NearRow Near(int z)
        {
            if (!m_rows.TryGetValue(z, out NearRow? row)) m_rows[z] = row = new NearRow(Fit, Cuts, z, m_cull);
            return row;
        }
        public ZonePoints(List<RoadSpatialGrid.RoadPoint> all, WorldGenerator? world, RoadRules rules)
        {
            m_cull = rules.CullFarPoints;
            All = all; Fill = FillExtras(all, world, rules); Shoulder = ShoulderExtras(all, world); Fit = FitPoints.Of(all, Fill, Shoulder); Cuts = all.FindAll(rp => rp.cutOnly); Entering = RoadTerrainModifier.Entering(all);
        }
    }

    private sealed class NearRowScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<RoadSpatialGrid.RoadPoint> CutsBuf = new();
        public int[] FitBuf = System.Array.Empty<int>();

        public int[] EnsureFit(int n)
        {
            if (FitBuf.Length < n) FitBuf = new int[System.Math.Max(n, FitBuf.Length * 2)];
            return FitBuf;
        }

        internal override void Clear()
        {
            CutsBuf.Clear(); CutsBuf.TrimExcess();
            FitBuf = System.Array.Empty<int>();
        }
    }

    [System.ThreadStatic] private static NearRowScratch? t_nearRowScratch;

    private static NearRowScratch NearRowScratchMine()
    {
        NearRowScratch? s = t_nearRowScratch;
        if (s == null || s.Released) t_nearRowScratch = s = new NearRowScratch();
        return s;
    }

    /// <summary>A zone's points that can reach a vertex on one row across it (the vertices at one z): what
    /// <see cref="WrittenDelta"/> reads there in their stead, the same ground to the bit. A staircase puts hundreds of cuts
    /// in a zone, and each reaches a few metres.</summary>
    private sealed class NearRow
    {
        private readonly FitPoints m_points;
        private readonly List<RoadSpatialGrid.RoadPoint>? m_allCuts;
        private readonly bool m_cull;
        /// <summary>The cuts within their reach of the row, in the zone's order.</summary>
        public List<RoadSpatialGrid.RoadPoint> Cuts;
        /// <summary>The points the fit reads (<see cref="BlendedHeight"/>), by index in the zone's order; null: all of them, where
        /// the far ones are not passed over (RoadRules.CullFarPoints).</summary>
        public int[]? Fit;
        public int FitCount;

        public NearRow(FitPoints points, List<RoadSpatialGrid.RoadPoint> cuts, float z, bool cull)
        {
            m_points = points;
            m_cull = cull;
            NearRowScratch scratch = NearRowScratchMine();
            if (cuts.Count == 0)
            {
                Cuts = cuts;
            }
            else
            {
                List<RoadSpatialGrid.RoadPoint> buf = scratch.CutsBuf;
                FilterCuts(cuts, z, buf);
                if (buf.Count == 0) Cuts = NoPoints;
                else if (buf.Count == cuts.Count) Cuts = cuts;
                else { Cuts = new List<RoadSpatialGrid.RoadPoint>(buf.Count); Cuts.AddRange(buf); }
                buf.Clear();
            }
            if (!cull) return;
            int[] tmp = scratch.EnsureFit(points.Count);
            int n = FilterFit(points, z, tmp);
            if (n == 0) Fit = System.Array.Empty<int>();
            else { Fit = new int[n]; System.Array.Copy(tmp, Fit, n); }
            FitCount = n;
        }

        private NearRow(FitPoints points, List<RoadSpatialGrid.RoadPoint> allCuts, bool cull)
        {
            m_points = points;
            m_allCuts = allCuts;
            m_cull = cull;
            Cuts = allCuts.Count == 0 ? allCuts : new List<RoadSpatialGrid.RoadPoint>();
            Fit = cull ? new int[points.Count] : null;
        }

        public static NearRow Reusable(FitPoints points, List<RoadSpatialGrid.RoadPoint> allCuts, bool cull) =>
            new NearRow(points, allCuts, cull);

        public void Fill(float z)
        {
            List<RoadSpatialGrid.RoadPoint> allCuts = m_allCuts!;
            if (allCuts.Count > 0) FilterCuts(allCuts, z, Cuts);
            if (!m_cull) return;
            FitCount = FilterFit(m_points, z, Fit!);
        }

        private static void FilterCuts(List<RoadSpatialGrid.RoadPoint> src, float z, List<RoadSpatialGrid.RoadPoint> dst)
        {
            dst.Clear();
            for (int i = 0; i < src.Count; i++)
            {
                RoadSpatialGrid.RoadPoint c = src[i];
                if (FloatBits.Abs(c.p.y - z) <= CutReach(Mathf.Sqrt(c.w2)) + 0.01f) dst.Add(c);
            }
        }

        private static int FilterFit(FitPoints points, float z, int[] dst)
        {
            int n = 0;
            for (int k = 0; k < points.Count; k++)
                if ((points.Levelled[k] || points.PaintOnly[k]) && FloatBits.Abs(points.Y[k] - z) <= points.Far[k]) dst[n++] = k;
            return n;
        }

        /// <summary>Whether any of the points may reach the vertex at <paramref name="vertex"/>, on this row: the vertices an
        /// incremental write rewrites, every one whose fit those points enter (<see cref="BlendedHeight"/>, the road's last
        /// stretch past an end).</summary>
        public bool AnyReaches(Vector2 vertex)
        {
            for (int j = 0; j < FitCount; j++)
            {
                int k = Fit![j];
                float dx = m_points.X[k] - vertex.x, dy = m_points.Y[k] - vertex.y;
                if (dx * dx + dy * dy < m_points.FarSq[k]) return true;
            }
            return false;
        }
    }

    /// <summary>The zones <see cref="FinishedGround"/> has read, each one's points once (<see cref="ZonePoints"/>), with the
    /// road not stored yet as it stood when they were made (<see cref="AsStored"/>): shared by the readers one pass makes
    /// of the same network (<see cref="SharedPaintHeight"/>'s ground and the road's surface).</summary>
    private sealed class FinishedZones
    {
        private readonly Storing? m_storing = t_storing;
        private readonly Dictionary<Vector2s, ZonePoints> m_zones = new();
        private Vector2s m_lastZone;
        private ZonePoints? m_last;

        internal ZonePoints For(Vector2s zone, RoadRules rules)
        {
            if (m_last != null && m_lastZone.x == zone.x && m_lastZone.y == zone.y) return m_last;
            if (!m_zones.TryGetValue(zone, out ZonePoints? points))
                m_zones[zone] = points = new ZonePoints(PointsInZone(zone, m_storing), WorldGenerator.instance, rules);
            m_lastZone = zone; m_last = points;
            return points;
        }

        internal StairStructures.WalkFloor? Walks => m_storing?.Walks;
    }

    /// <summary>The ground a vertex holds before any road writes it, as the writer reads it: the natural height, or inside a
    /// location's footprint (<paramref name="inside"/>) the ground it leaves as it is published (<see cref="PlacedLocations.GroundAt(Vector2)"/>),
    /// NaN where that is not known. <see cref="FinishedGround"/> and <see cref="Unwritten"/> read it.</summary>
    private static float BaseGround(Vector2 v, System.Func<int, int, float> natural, out bool inside)
    {
        inside = RoadLocationProtection.ContainsPlace(v);
        return inside ? FootprintGround(v) : natural(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.y));
    }

    /// <summary><see cref="BaseGround(Vector2, System.Func{int, int, float}, out bool)"/> between the vertices: the same ground
    /// in a footprint, outside it the natural ground at the point itself. What the fill spread samples round a road point
    /// (<see cref="FillExtras"/>), so a fill beside a placed location is judged on the ground the writer levels from.</summary>
    private static float BaseGround(float x, float z, WorldGenerator world)
    {
        var v = new Vector2(x, z);
        return RoadLocationProtection.ContainsPlace(v) ? FootprintGround(v) : NaturalGround.UnderTheWriter(x, z, world);
    }

    /// <summary>Whether <paramref name="cuts"/> are written at <paramref name="vertex"/> inside a footprint:
    /// wherever the vertex is off the ground the writer leaves to its Location (RoadLocationProtection.KeepsGround, the
    /// ground under its pieces). The writer (<see cref="ModifyVertexHeights"/>, <see cref="RoadWrite"/>,
    /// <see cref="RoadDelta"/>) and every predictor of it (<see cref="FinishedGround"/>, <see cref="Unwritten"/>) read it. Over a kept
    /// rock they are, held at its real top (<see cref="HeldOffKeptGround"/>); only where the ground is kept
    /// whole are they not.</summary>
    private static bool CutsInside(Vector2 vertex, List<RoadSpatialGrid.RoadPoint> cuts) =>
        cuts.Count > 0 && !float.IsPositiveInfinity(RoadLocationProtection.CutFloor(vertex));

    /// <summary>A staircase's cut <paramref name="cut"/> at <paramref name="vertex"/>, held off the ground the writer leaves to a
    /// Location (RoadLocationProtection.CutFloor): never lower than the real top of a rock it keeps there (a cut takes the dirt down to
    /// the rock, never into it), none where it keeps the ground whole (infinity). Read by
    /// <see cref="CutAt(List{RoadSpatialGrid.RoadPoint}, Vector2, StairStructures.WalkFloor?)"/>, the writer's, and by its
    /// plan-time twin over a plan's cuts, so both write the same.</summary>
    private static float HeldOffKeptGround(float cut, Vector2 vertex) => Mathf.Max(cut, RoadLocationProtection.CutFloor(vertex));

    /// <summary>The ground a location's footprint holds before roads, as published; NaN where it is not known.</summary>
    private static float FootprintGround(Vector2 v) => PlacedLocations.GroundAt(v) ?? float.NaN;

    /// <summary>The road's earthwork and a staircase's cut at a vertex (<see cref="WrittenDelta"/>), null where they write
    /// none.</summary>
    private static float? RoadDelta(Vector2 vertex, float baseHeight, float current, bool inside, FitPoints roadPoints,
        List<RoadSpatialGrid.RoadPoint> cuts, List<RoadSpatialGrid.RoadPoint> entering, out BlendResult blend,
        StairStructures.WalkFloor? walks = null, NearRow? near = null)
    {
        blend = inside
            ? CalculateBlendedHeight(entering, vertex, baseHeight, bounded: true)
            : BlendedHeight(roadPoints, vertex, baseHeight, only: near?.Fit, onlyCount: near?.FitCount ?? 0);
        float cut = (!inside || CutsInside(vertex, cuts)) && cuts.Count > 0 ? CutAt(near?.Cuts ?? cuts, vertex, walks) : float.PositiveInfinity;
        if (blend.InfluencingPoints == 0 && float.IsPositiveInfinity(cut)) return null;
        float finalHeight = blend.InfluencingPoints == 0 ? current : RoadTarget(blend, vertex, baseHeight);
        bool cutHere = cut < finalHeight;
        if (blend.InfluencingPoints == 0 && !cutHere) return null;
        if (cutHere) finalHeight = cut;
        float delta = Clamped(finalHeight - baseHeight);
        return Writes(delta, blend.MaxBlend) || cutHere ? delta : null;
    }

    /// <summary>A road not stored yet, as the finished-ground predictor reads it while a verdict is made before its road is
    /// stored (<see cref="AsStored"/>): its points as it would store them, and the stored points it raises to new heights.</summary>
    private sealed class Storing
    {
        public readonly List<RoadSpatialGrid.RoadPoint> Added;
        /// <summary>The stored points it raises by the commit's own rule (RoadSpatialGrid.Raises): which moves, to what.</summary>
        public readonly RoadSpatialGrid.Raises Raises;
        /// <summary>Its staircases' walks (StairStructures.WalkFloor), which floor the cuts under them as once they are stored.</summary>
        public readonly StairStructures.WalkFloor? Walks;
        /// <summary>The stored cuts its landing takes back (RoadStairRuns.CutsTakenBack), left out; null for none.</summary>
        public readonly RoadSpatialGrid.CutsTakenBack? Removed;
        public Storing(List<RoadSpatialGrid.RoadPoint> added, RoadSpatialGrid.Raises raised, IEnumerable<StairRun>? runs = null,
            RoadStairRuns.FlightLanding? landing = null)
        {
            Added = added; Raises = raised;
            Walks = runs != null || landing != null
                ? new StairStructures.WalkFloor(runs ?? System.Array.Empty<StairRun>(), landing?.Run, landing?.Trimmed) : null;
            Removed = landing != null ? RoadStairRuns.CutsTakenBack(landing) : null;
        }

        /// <summary>A stored point as it will stand once the road is: null where its landing takes it back, else at the height
        /// its raises take it to.</summary>
        public RoadSpatialGrid.RoadPoint? AsItWillStand(RoadSpatialGrid.RoadPoint rp, int me)
        {
            if (Removed != null && Removed.Takes(rp, me)) return null;
            if (Raises.To(rp, me, out float to)) rp.h = to;
            return rp;
        }
    }

    /// <summary>The road the predictor made on this thread reads as stored (<see cref="AsStored"/>); null: the network as it stands.</summary>
    [System.ThreadStatic] private static Storing? t_storing;
    /// <summary>The network as a road not stored yet would leave it, on this thread, by identity (null: as stored); a remembered
    /// piece (RoadSpatialGrid's) is keyed by it.</summary>
    internal static object? StoringNow => t_storing;

    /// <summary>
    /// Until disposed, every finished-ground predictor made on this thread (<see cref="FinishedGround"/>, so
    /// StructureGround.Vertices and StructureGround.At) reads the network as it will stand once a road not stored yet is:
    /// <paramref name="added"/>, its points as it would store them, gathered by each zone as stored points are
    /// (RoadSpatialGrid.Gathers), the stored points it raises (<paramref name="raised"/>) at their new heights, and its
    /// staircases (<paramref name="runs"/>) flooring the cuts under their walks as once they are stored (StairStructures.CutFloor,
    /// <see cref="CutAt"/>). What a structure's verdict before its road is stored reads (RoadNetworkGenerator.BuiltRefusal, RoadNetworkGenerator.InAnotherLocation,
    /// RoadNetworkGenerator.WithNoKit, RoadNetworkGenerator.StairsRefusal): the ground its first build reads, the road's own
    /// earthwork at its ends in it; the built road those checks read too (<see cref="PointsNear"/>).
    /// </summary>
    internal static System.IDisposable AsStored(List<RoadSpatialGrid.RoadPoint> added, List<(RoadSpatialGrid.RoadPoint at, float to)> raised,
        IEnumerable<StairRun>? runs = null) => AsStored(added, new RoadSpatialGrid.Raises(raised), runs);

    /// <summary><see cref="AsStored(List{RoadSpatialGrid.RoadPoint}, List{ValueTuple{RoadSpatialGrid.RoadPoint, float}}, IEnumerable{StairRun}?)"/>
    /// with the stored points raised by <paramref name="raised"/>, in its stages (a road's crossings', then its landing's).</summary>
    internal static System.IDisposable AsStored(List<RoadSpatialGrid.RoadPoint> added, RoadSpatialGrid.Raises raised, IEnumerable<StairRun>? runs = null,
        RoadStairRuns.FlightLanding? landing = null)
    {
        var restore = new Restore(t_storing);
        t_storing = new Storing(added, raised, runs, landing);
        return restore;
    }

    private sealed class Restore : System.IDisposable
    {
        private readonly Storing? m_before;
        public Restore(Storing? before) { m_before = before; }
        public void Dispose() => t_storing = m_before;
    }

    /// <summary>A zone's points as the writer gathers them (RoadSpatialGrid.GetRoadPointsInZone), with a road not stored yet
    /// (<paramref name="storing"/>) as it would be: the stored points it raises at their new heights, its own gathered.</summary>
    private static List<RoadSpatialGrid.RoadPoint> PointsInZone(Vector2s zone, Storing? storing)
    {
        List<RoadSpatialGrid.RoadPoint> stored = RoadSpatialGrid.GetRoadPointsInZone(zone);
        if (storing == null) return stored;
        Vector3 centre = ZoneSystem.GetZonePos(zone);
        List<RoadSpatialGrid.RoadPoint> addedList = storing.Added;
        int addedCount = 0;
        for (int i = 0; i < addedList.Count; i++)
            if (RoadSpatialGrid.Gathers(centre, addedList[i])) addedCount++;
        var with = new List<RoadSpatialGrid.RoadPoint>(stored.Count + addedCount);
        int me = CrossIslandReads.Me;
        for (int i = 0; i < stored.Count; i++)
            if (storing.AsItWillStand(stored[i], me) is RoadSpatialGrid.RoadPoint now) with.Add(now);
        if (addedCount > 0)
        {
            for (int i = 0; i < addedList.Count; i++)
                if (RoadSpatialGrid.Gathers(centre, addedList[i])) with.Add(addedList[i]);
        }
        return with;
    }

    /// <summary>
    /// Every road point within <paramref name="radius"/> of <paramref name="at"/> as the network stands
    /// (RoadSpatialGrid.GetRoadPointsNearPosition), and within <see cref="AsStored"/> as it will stand once the road not
    /// stored yet is: the stored points it raises at their new heights, its own points as it would store them. What the
    /// built-road checks read (StructureEnds.BuiltRoadNear: RoadNetworkGenerator.BuiltRefusal), so a verdict made before its
    /// road is stored reads the road as the predictor does, its own fill at its structures' ends in it.
    /// </summary>
    internal static List<RoadSpatialGrid.RoadPoint> PointsNear(Vector3 at, float radius)
    {
        List<RoadSpatialGrid.RoadPoint> stored = RoadSpatialGrid.GetRoadPointsNearPosition(at, radius);
        Storing? storing = t_storing;
        if (storing == null) return stored;
        var with = new List<RoadSpatialGrid.RoadPoint>(stored.Count);
        int me = CrossIslandReads.Me;
        foreach (RoadSpatialGrid.RoadPoint rp in stored) if (storing.AsItWillStand(rp, me) is RoadSpatialGrid.RoadPoint now) with.Add(now);
        Vector2 centre = new(at.x, at.z);
        float radiusSq = radius * radius;
        foreach (RoadSpatialGrid.RoadPoint rp in storing.Added)
            if ((rp.p - centre).sqrMagnitude <= radiusSq) with.Add(rp);
        return with;
    }

    /// <summary>
    /// The surface of the road nearest <paramref name="at"/> within <paramref name="reach"/>: its height, how far its point is
    /// and that point's road width, as the network stands (RoadSpatialGrid.TryGetRoadHeightWithin) and within
    /// <see cref="AsStored"/> as it will stand once the road not stored yet is (<see cref="PointsNear"/>: its own points, the
    /// stored ones it raises at their new heights). What the end reader stands a walker on (StairEnds.WithRoads), so a
    /// staircase's ends read before its road is stored read that road as the audit reads it once it is.
    /// </summary>
    internal static bool RoadHeightNear(Vector2 at, float reach, out float height, out float distance, out float width, bool painted = false)
    {
        if (t_storing == null) return RoadSpatialGrid.TryGetRoadHeightWithin(at, reach, out height, out distance, out width, painted);
        // The one reader of a road's height (RoadSpatialGrid.SurfaceReader), over the points as they will stand, as far
        // round as the nearest one's fit may reach.
        float widest = 0f;
        List<RoadSpatialGrid.RoadPoint> near = PointsNear(new Vector3(at.x, 0f, at.y), reach);
        foreach (RoadSpatialGrid.RoadPoint rp in near) if (rp.IsRoad && (!painted || !rp.unpainted) && rp.w > widest) widest = rp.w;
        List<RoadSpatialGrid.RoadPoint> around = PointsNear(new Vector3(at.x, 0f, at.y), reach + FitReach(widest));
        return (t_storedSurface ??= new RoadSpatialGrid.SurfaceReader()).ResetOver(around).Read(at, reach, out height, out distance, out width, painted);
    }

    /// <summary>
    /// A road's points at exactly <paramref name="at"/>, in order, as the network stores them (RoadSpatialGrid.StoredAt), and
    /// within <see cref="AsStored"/> as it will once the road not stored yet is: its own points as it would store them, the
    /// stored ones at the heights it raises them to. Null where any is not there. What a staircase's end reads its road's
    /// slope on (StairRoad.Stored).
    /// </summary>
    internal static RoadSpatialGrid.RoadPoint[]? StoredAt(IReadOnlyList<Vector2> at)
    {
        Storing? storing = t_storing;
        if (storing == null) return RoadSpatialGrid.StoredAt(at);
        var found = new RoadSpatialGrid.RoadPoint[at.Count];
        int me = CrossIslandReads.Me;
        for (int i = 0; i < at.Count; i++)
        {
            Vector2 p = at[i];
            int k = storing.Added.FindIndex(rp => rp.IsRoad && rp.p.x == p.x && rp.p.y == p.y);
            if (k >= 0) { found[i] = storing.Added[k]; continue; }
            if (RoadSpatialGrid.StoredAt(new[] { p }) is not { } stored || storing.AsItWillStand(stored[0], me) is not RoadSpatialGrid.RoadPoint now)
                return null;
            found[i] = now;
        }
        return found;
    }

    /// <summary>
    /// The ground the terrain writer will leave at whole-metre vertices (the game's heightmap vertices), for a
    /// zone no player has dug, built from the network as it now stands: the natural height, or inside a location the
    /// ground it leaves as it is published (<see cref="PlacedLocations.GroundAt(Vector2)"/>, the writer's own lookup); then the
    /// road's earthwork and the staircases' cuts, exactly as <see cref="ModifyVertexHeights"/> writes them from the zone's
    /// points. NaN inside a location whose ground is not known yet (not placed first, and its saved placement not read). Cached per vertex and per
    /// zone; one caller at a time (built for a pass after generation, or an append on the main thread).
    /// With <paramref name="roadSurface"/>, the road's surface before cuts and held ground, as its paint reads it
    /// (<see cref="RoadLevelDelta"/>). The one owner of ground readers (docs/OWNERS.md).
    /// </summary>
    internal static System.Func<int, int, float> FinishedGround(System.Func<int, int, float> natural, RoadRules rules, bool roadSurface = false) =>
        FinishedGround(natural, roadSurface, new FinishedZones(), rules);

    /// <summary><see cref="FinishedGround(System.Func{int, int, float}, bool)"/> reading its zones through
    /// <paramref name="zones"/>, which another reader of the same pass may share.</summary>
    private static System.Func<int, int, float> FinishedGround(System.Func<int, int, float> natural, bool roadSurface, FinishedZones zones, RoadRules rules)
    {
        var heights = new Dictionary<Vector2i, float>(RoadGridComparer.Instance);
        return (x, z) =>
        {
            var key = new Vector2i(x, z);
            if (heights.TryGetValue(key, out float known)) return known;
            var v = new Vector2(x, z);
            float baseHeight = BaseGround(v, natural, out bool inside);
            float h = baseHeight;
            if (!float.IsNaN(baseHeight))
            {
                ZonePoints points = zones.For(ZoneSystem.GetZone(new Vector3(x, 0f, z)), rules);
                List<RoadSpatialGrid.RoadPoint> entering = inside ? EnteringAt(v, points.Entering) : NoPoints;
                float? written = roadSurface
                    ? RoadLevelDelta(inside ? CalculateBlendedHeight(entering, v, baseHeight, bounded: true)
                        : BlendedHeight(points.Fit, v, baseHeight), v, baseHeight)
                    : WrittenDelta(v, baseHeight, baseHeight, inside, points.Fit, points.Cuts, entering, out _, zones.Walks, points.Near(z));
                if (written is float delta) h = baseHeight + delta;
            }
            heights[key] = h;
            return h;
        };
    }

    /// <summary>
    /// How far past a cut's own reach its batter runs: the cut climbs back to
    /// the natural ground at <see cref="CutBatterSlope"/> instead of standing
    /// as a wall. Cut flat to its reach and no further, a staircase sat in a
    /// trench with sheer dirt sides.
    /// </summary>
    public const float CutBatterReach = 3f;
    /// <summary>Rise over run of a cut's batter.</summary>
    public const float CutBatterSlope = 1f;

    /// <summary>The height the staircases' cuts take the ground to at this vertex (infinity for none): the lowest any cut within
    /// reach asks for (<see cref="LowestCut"/>), but never below a walk over it: under a walked piece no lower than just under
    /// its walking surface (StairStructures.CutFloor; with <paramref name="walks"/>, a road's staircases read before it is
    /// stored, as once they are: RoadTerrainModifier.AsStored, Unwritten). A cut uncovers a walk and the headroom over it; the ground under a
    /// flight, which its supports stand in, stays. The one owner of what the terrain writer does (docs/OWNERS.md).</summary>
    internal static float CutAt(List<RoadSpatialGrid.RoadPoint> cuts, Vector2 vertex, StairStructures.WalkFloor? walks = null)
    {
        float cut = LowestCut(cuts, vertex);
        return float.IsPositiveInfinity(cut) ? cut : HeldOffKeptGround(Mathf.Max(cut, StairStructures.CutFloor(vertex, walks)), vertex);
    }

    /// <summary>The lowest height any cut within reach asks for at this vertex
    /// (infinity for none): its own height within its reach, climbing on the
    /// batter beyond.</summary>
    internal static float LowestCut(List<RoadSpatialGrid.RoadPoint> cuts, Vector2 vertex)
    {
        float lowest = float.PositiveInfinity;
        foreach (var c in cuts)
        {
            float h = CutHeightAt(c.p, c.h, Mathf.Sqrt(c.w2) * 0.5f, vertex);
            if (h < lowest) lowest = h;
        }
        return lowest;
    }

    /// <summary>The height one cut at <paramref name="at"/>, <paramref name="height"/> high within <paramref name="reach"/>, asks of
    /// <paramref name="vertex"/>: its own height within its reach, climbing on the batter beyond it, infinity past that
    /// (<see cref="CutBatterReach"/>). The one formula of a cut's ground, for the writer and for what predicts it. The one owner of what the terrain writer does (docs/OWNERS.md).</summary>
    internal static float CutHeightAt(Vector2 at, float height, float reach, Vector2 vertex)
    {
        float d = (at - vertex).magnitude;
        if (d > reach + CutBatterReach) return float.PositiveInfinity;
        return height + Mathf.Max(0f, d - reach) * CutBatterSlope;
    }

    /// <summary>How far from a staircase's cut its ground is changed: the cut's own reach and its batter (the writer's reach,
    /// <see cref="LowestCut"/>). The one owner of what the terrain writer does (docs/OWNERS.md).</summary>
    internal const float StairCutReach = StairLayout.CutRadius + CutBatterReach;

    /// <summary>How far from a cut-only point of stored width <paramref name="width"/> its ground is changed (half the width and the
    /// batter): <see cref="StairCutReach"/> for a staircase's cut (<see cref="StairLayout.CutWidth"/>), more for a wider crossing cut.</summary>
    internal static float CutReach(float width) => width * 0.5f + CutBatterReach;

    /// <summary>A vertex spacing past a cut's reach that a zone still gathers it, so the zone next door, holding the same border
    /// vertices, sees it too.</summary>
    internal const float CutGatherPad = 1f;

    /// <summary>
    /// The ground <paramref name="ground"/> at (<paramref name="x"/>, <paramref name="z"/>) as the writer leaves it under the
    /// not yet written staircase cuts <paramref name="cuts"/> (a plan's, each a point and its height, at the staircase cut's
    /// radius): lowered to the lowest cut within reach, climbing back on the batter, as <see cref="RoadDelta"/> does. Read-only,
    /// for what predicts the writer (the walking floor a built staircase holds the cut above is not read: nothing stands yet).
    /// The one owner of what the terrain writer does (docs/OWNERS.md).
    /// </summary>
    internal static float GroundAfterCuts(float ground, IReadOnlyList<Vector3> cuts, float x, float z)
    {
        float lowest = LowestCut(cuts, new Vector2(x, z));
        return lowest < ground ? lowest : ground;
    }

    /// <summary><see cref="CutAt(List{RoadSpatialGrid.RoadPoint}, Vector2, StairStructures.WalkFloor?)"/> of a plan's cuts not yet
    /// stored (<paramref name="cuts"/>, each a point and its height at the staircase cut's radius, <see cref="StairLayout.CutRadius"/>):
    /// the same composition, the lowest cut within reach held at the walk floor (StairStructures.CutFloor on <paramref name="walks"/>),
    /// infinity for none. What a pad reads its own staircase's cuts by (RoadEndRing.PadUnder): the one hold of a cut under a walk.</summary>
    internal static float CutAt(IReadOnlyList<Vector3> cuts, Vector2 vertex, StairStructures.WalkFloor? walks = null)
    {
        float cut = LowestCut(cuts, vertex);
        return float.IsPositiveInfinity(cut) ? cut : HeldOffKeptGround(Mathf.Max(cut, StairStructures.CutFloor(vertex, walks)), vertex);
    }

    /// <summary><see cref="LowestCut(List{RoadSpatialGrid.RoadPoint}, Vector2)"/> of a plan's cuts not yet stored, each at the
    /// staircase cut's radius (<see cref="StairLayout.CutRadius"/>, the width it is stored at, <see cref="StairLayout.CutWidth"/>).</summary>
    internal static float LowestCut(IReadOnlyList<Vector3> cuts, Vector2 vertex)
    {
        float lowest = float.PositiveInfinity;
        for (int i = 0; i < cuts.Count; i++)
        {
            Vector3 c = cuts[i];
            float h = CutHeightAt(new Vector2(c.x, c.z), c.y, StairLayout.CutRadius, vertex);
            if (h < lowest) lowest = h;
        }
        return lowest;
    }

    /// <summary>The fill spread per road point (null when it is off): it samples the ground the writer levels from round
    /// each point (<see cref="BaseGround(float, float, WorldGenerator)"/>: in a placed location's footprint the ground it
    /// leaves, elsewhere the natural ground), so it is worked out once per set of points.</summary>
    /// <remarks>Also the shoulder a road lays over shallows it was let through on beside a location
    /// (<see cref="RoadShoreFill.Reach"/>), the wider of the two: a fill spread too, within its
    /// widest (<see cref="RoadEarthworkNoise.FillSpreadMax"/>, the zone gather's pad), and off with it.</remarks>
    internal static float[]? FillExtras(List<RoadSpatialGrid.RoadPoint> roadPoints, WorldGenerator? world, RoadRules rules)
    {
        if (!(RoadEarthworkNoise.FillSpread > 0f) || world == null) return null;
        bool shore = RoadShoreFill.FillDepth > 0f && RoadPathfinder.SqueezeCorridor > 0f;
        var fillExtra = new float[roadPoints.Count];
        for (int k = 0; k < roadPoints.Count; k++)
            if (roadPoints[k].Levelled)
            {
                fillExtra[k] = RoadEarthworkNoise.FillExtra(roadPoints[k].p, roadPoints[k].h, (x, z) => BaseGround(x, z, world));
                if (shore)
                    fillExtra[k] = Mathf.Max(fillExtra[k], RoadShoreFill.Reach(world, roadPoints[k].p, roadPoints[k].w, rules));
            }
        return fillExtra;
    }

    /// <summary>The raised-ridge flat-top shoulder widening per road point (null when fill spread is off or no world):
    /// samples the ground the writer levels from (<see cref="BaseGround(float, float, WorldGenerator)"/>) on opposite sides
    /// of each painted road point (<see cref="RoadEarthworkNoise.RidgeShoulderExtra"/>). Skips mounds and unpainted
    /// staircase/bridge end pads (never painted, never widened past their structure).</summary>
    internal static float[]? ShoulderExtras(List<RoadSpatialGrid.RoadPoint> roadPoints, WorldGenerator? world)
    {
        if (!(RoadEarthworkNoise.FillSpread > 0f) || world == null) return null;
        var shoulder = new float[roadPoints.Count];
        for (int k = 0; k < roadPoints.Count; k++)
            if (roadPoints[k].IsRoad && !roadPoints[k].unpainted)
                shoulder[k] = RoadEarthworkNoise.RidgeShoulderExtra(roadPoints[k].p, roadPoints[k].h, (x, z) => BaseGround(x, z, world));
        return shoulder;
    }

    /// <summary>The height the road asks for at a vertex its points reach: the level blend, with the earthwork noise on
    /// its face, kept between the natural ground and the road's height, so the noise never digs a fill face below the
    /// ground nor raises a cut face above it (a dip at a fill's toe stood its whole height as one wall).</summary>
    private static float RoadTarget(BlendResult blend, Vector2 vertex, float baseHeight) =>
        RoadTarget(blend, vertex, baseHeight, RoadEarthworkNoise.Amplitude);

    private static float RoadTarget(BlendResult blend, Vector2 vertex, float baseHeight, float noiseAmplitude) =>
        Mathf.Clamp(Mathf.Lerp(baseHeight, blend.TargetHeight, blend.MaxBlend)
            + RoadEarthworkNoise.FaceBump(vertex, blend.MaxBlend, blend.TargetHeight - baseHeight, blend.FaceWidth, noiseAmplitude),
            Mathf.Min(baseHeight, blend.TargetHeight), Mathf.Max(baseHeight, blend.TargetHeight));

    /// <summary>Whether a vertex is written at all, for a change this big at this blend.</summary>
    private static bool Writes(float delta, float maxBlend) =>
        FloatBits.Abs(delta) > RoadConstants.MinHeightDeltaThreshold || maxBlend > RoadConstants.MinBlendForModification;

    /// <summary>
    /// The height a road's earthwork leaves at a vertex outside every footprint, from
    /// <paramref name="baseHeight"/>: what <see cref="ModifyVertexHeights"/> writes there
    /// on a zone no player has dug and no staircase cuts (the writer's own <see cref="RoadDelta"/>, with no cuts).
    /// Any thread: reads only its arguments.
    /// </summary>
    internal static float ModelledHeight(List<RoadSpatialGrid.RoadPoint> roadPoints, Vector2 vertex, float baseHeight, float[]? fillExtra, float[]? shoulderExtra = null)
    {
        var none = new List<RoadSpatialGrid.RoadPoint>();
        return RoadDelta(vertex, baseHeight, baseHeight, false, FitPoints.Of(roadPoints, fillExtra, shoulderExtra), none, none, out _) is float delta ? baseHeight + delta : baseHeight;
    }

    /// <summary>
    /// The height this writer writes at <paramref name="vertex"/> from <paramref name="roadPoints"/> over
    /// <paramref name="baseHeight"/>, before the game's clamp (<see cref="Clamped"/>): the road's surface as it fits it
    /// (<see cref="CalculateBlendedHeight"/>: the line along the road, <see cref="FitHeightAtVertex"/>, past a road's end its
    /// own last stretch), blended into the ground past each point's flat core with the face noise
    /// (<see cref="RoadTarget"/>), as <see cref="RoadDelta"/> writes it outside a footprint where no staircase cuts; the
    /// ground itself where no point reaches. With no fill spread (it is read round each stored point, from the ground).
    /// What the earthwork cap measures a road by (RoadNetworkGenerator.EarthworkAcross). Any thread: reads only its
    /// arguments. The one owner of what the terrain writer does (docs/OWNERS.md).
    /// </summary>
    internal static float WrittenAt(List<RoadSpatialGrid.RoadPoint> roadPoints, Vector2 vertex, float baseHeight) =>
        Written(CalculateBlendedHeight(roadPoints, vertex, baseHeight), vertex, baseHeight);

    /// <summary><see cref="WrittenAt(List{RoadSpatialGrid.RoadPoint}, Vector2, float)"/> from the points of
    /// <paramref name="roadPoints"/> (laid out once: <see cref="FitPoints"/>, no fill spread) at the first
    /// <paramref name="count"/> indices of <paramref name="only"/>, in that order: the same height to the bit as from a list of
    /// those points.</summary>
    internal static float WrittenAt(FitPoints roadPoints, int[] only, int count, Vector2 vertex, float baseHeight) =>
        Written(BlendedHeight(roadPoints, vertex, baseHeight, false, only, count), vertex, baseHeight);

    /// <summary><see cref="WrittenAt(FitPoints, int[], int, Vector2, float)"/> with precomputed squared distances
    /// (<paramref name="onlyDistSq"/>) and hoisted <paramref name="rules"/>.</summary>
    internal static float WrittenAt(FitPoints roadPoints, int[] only, float[] onlyDistSq, int count, Vector2 vertex, float baseHeight, RoadRules rules) =>
        Written(BlendedHeight(roadPoints, vertex, baseHeight, false, only, count, onlyDistSq, rules), vertex, baseHeight, rules.FaceNoise);

    /// <summary>Verdict-only earthwork check for <see cref="RoadNetworkGenerator.WithinEarthworkCap"/> using only road points
    /// within the vertex's actual influence reach (no stretch points needed): returns <see cref="float.NaN"/> when
    /// <c>|WrittenAt - baseHeight| &lt;= cap - 1e-4f</c> is proved, a sentinel strictly past <paramref name="cap"/> when flat-core
    /// failure is proved, or sets <paramref name="needsFallback"/> to <c>true</c> when the full fit (with stretch points) is
    /// required.</summary>
    internal static float WithinCapAt(FitPoints roadPoints, int[] only, float[] onlyDistSq, int count, Vector2 vertexPos,
        float baseHeight, float cap, RoadRules rules, float minNearH, out bool needsFallback)
    {
        needsFallback = false;
        if (count == 0) return baseHeight;
        if (!(cap > 1e-4f) || float.IsPositiveInfinity(cap) || roadPoints.Fill != null || roadPoints.Shoulder != null)
        {
            needsFallback = true;
            return 0f;
        }

        float batterPerMetre = rules.BatterPerMetre;
        float batterThreshold = rules.BatterThreshold;
        float batterMaxExtra = rules.BatterMaxExtra;
        bool anyBatter = batterPerMetre > 0f && batterMaxExtra > 0f && baseHeight > minNearH + batterThreshold;
        float flatCoreRatio = rules.FlatCoreRatio;
        float noiseAmp = rules.FaceNoise;
        float noiseWidthVar = rules.FaceWidthVariation;
        float baseMargin = RoadConstants.TerrainBlendMargin * (1f + FloatBits.Abs(noiseWidthVar));
        float maxBatterHere = anyBatter ? BatterExtra(BatterDivergence(minNearH, baseHeight), batterPerMetre, batterThreshold, batterMaxExtra) : 0f;
        float maxMarginHere = baseMargin + maxBatterHere;
        bool cull = rules.CullFarPoints;
        float[] px = roadPoints.X, py = roadPoints.Y, pw = roadPoints.W, ph = roadPoints.H, farSq = roadPoints.FarSq;
        float vx = vertexPos.x, vy = vertexPos.y;

        double wSum = 0.0, xSum = 0.0, ySum = 0.0, hSum = 0.0;
        float maxBlend = 0f;
        for (int j = 0; j < count; j++)
        {
            int k = only[j];
            float distSq = onlyDistSq[j];
            if (cull && distSq >= farSq[k]) continue;
            float w = pw[k];
            float halfW = w * 0.5f;
            float maxR = halfW + maxMarginHere;
            if (distSq >= maxR * maxR) continue;
            float flatCore = halfW * flatCoreRatio;
            float pointBlend;
            if (distSq <= flatCore * flatCore)
            {
                pointBlend = 1f;
            }
            else
            {
                float margin = RoadConstants.TerrainBlendMargin * roadPoints.MarginFactor(k, noiseAmp, noiseWidthVar);
                if (anyBatter)
                    margin += BatterExtra(BatterDivergence(ph[k], baseHeight), batterPerMetre, batterThreshold, batterMaxExtra);
                float influenceRadius = halfW + margin;
                if (distSq >= influenceRadius * influenceRadius) continue;
                float dist = Mathf.Sqrt(distSq);
                pointBlend = RoadProfile.LevelBlend(dist, w, margin, flatCoreRatio, 0f);
                if (pointBlend <= 0f) continue;
            }
            double weight = pointBlend * pointBlend;
            wSum += weight;
            xSum += weight * (px[k] - vx);
            ySum += weight * (py[k] - vy);
            hSum += weight * ph[k];
            if (pointBlend > maxBlend) maxBlend = pointBlend;
        }
        if (wSum <= 0.0) return baseHeight;

        double invW = 1.0 / wSum;
        double mx = xSum * invW, my = ySum * invW, mh = hSum * invW;
        // Exact bound on FitHeightAtVertex: |b| <= HeightFitMaxGradient and |ms| = |ux*mx + uy*my| <= sqrt(mx^2 + my^2).
        // Valid for both level and pastEnd stretch fits because LineOf clamps |b| <= HeightFitMaxGradient in both cases.
        double maxExtrap = RoadConstants.HeightFitMaxGradient * System.Math.Sqrt(mx * mx + my * my);
        double diff = System.Math.Abs(mh - baseHeight);
        if (diff + maxExtrap <= cap - 1e-4) return float.NaN;
        if (maxBlend >= 1f && diff - maxExtrap > cap + 1e-4)
            return mh >= baseHeight ? baseHeight + cap + 1f : baseHeight - cap - 1f;

        needsFallback = true;
        return 0f;
    }

    /// <summary>Full-fit fallback for <see cref="WithinCapAt"/> when <c>|mh - baseHeight|</c> lies within the extrapolation
    /// band of <paramref name="cap"/>: skips <see cref="RoadEarthworkNoise.FaceBump"/> when <c>TargetHeight</c> alone proves
    /// the vertex strictly within cap.</summary>
    internal static float WithinCapFallback(FitPoints roadPoints, int[] only, float[] onlyDistSq, int count, Vector2 vertexPos,
        float baseHeight, float cap, RoadRules rules)
    {
        BlendResult blend = BlendedHeight(roadPoints, vertexPos, baseHeight, false, only, count, onlyDistSq, rules);
        if (blend.InfluencingPoints == 0) return baseHeight;
        if (cap > 1e-4f && !float.IsPositiveInfinity(cap) && FloatBits.Abs(blend.TargetHeight - baseHeight) <= cap - 1e-4f)
            return float.NaN;
        return RoadTarget(blend, vertexPos, baseHeight, rules.FaceNoise);
    }

    /// <summary>
    /// A road's surface at <paramref name="toward"/> as this writer fits it, read along the road from its point at
    /// <paramref name="at"/>: the fit there (<see cref="BlendedHeight"/>: the line along the road through the points of
    /// <paramref name="roadPoints"/> at the first <paramref name="count"/> indices of <paramref name="only"/>, read at
    /// <paramref name="at"/>), carried along that line's direction and gradient to <paramref name="toward"/>'s place along it,
    /// level across it (the writer's surface is level across a road). The batter is left out (no ground: the road's surface,
    /// not its earthwork's release). Read at the road's own point, where its neighbours reach with their whole weight, so a
    /// position at the edge of the band two roads mix over reads that road's surface, not the thin fringe of its blend.
    /// The one fit of a met road's height (RoadSpatialGrid.SurfaceReader).
    /// </summary>
    internal static float SurfaceAlong(FitPoints roadPoints, int[] only, int count, Vector2 at, Vector2 toward)
    {
        BlendResult blend = BlendedHeight(roadPoints, at, float.NegativeInfinity, false, only, count);
        double along = blend.LineX * (toward.x - at.x) + blend.LineY * (toward.y - at.y);
        return (float)(blend.TargetHeight + blend.Gradient * along);
    }

    private static float Written(BlendResult blend, Vector2 vertex, float baseHeight) =>
        blend.InfluencingPoints == 0 ? baseHeight : RoadTarget(blend, vertex, baseHeight);

    private static float Written(BlendResult blend, Vector2 vertex, float baseHeight, float noiseAmplitude) =>
        blend.InfluencingPoints == 0 ? baseHeight : RoadTarget(blend, vertex, baseHeight, noiseAmplitude);

    private struct BlendResult
    {
        public float TargetHeight;
        public float MaxBlend;
        /// <summary>The side slope's width (<see cref="RoadProfile.FaceWidth"/>) of the point that pulls hardest.</summary>
        public float FaceWidth;
        public int InfluencingPoints;
        /// <summary>The line along the road the height was read off (<see cref="LineOf"/>): its direction and gradient.</summary>
        public double LineX, LineY, Gradient;
    }

    /// <summary>How far the batter widens the release per metre of cut past <see cref="BatterThreshold"/>, as set
    /// (RoadRules.BatterPerMetre, the network's record: RoadRules.OfNetwork); fill gets nothing, see <see cref="BatterDivergence"/>.</summary>
    internal static float BatterPerMetre => RoadRules.OfNetwork.BatterPerMetre;

    /// <summary>How deep a cut has to be before the batter starts widening at all, as set (RoadRules.BatterThreshold, the
    /// network's record: RoadRules.OfNetwork).</summary>
    internal static float BatterThreshold => RoadRules.OfNetwork.BatterThreshold;

    /// <summary>The most the batter may add to the margin, however deep the cut, as set (RoadRules.BatterMaxExtra, the
    /// network's record: RoadRules.OfNetwork).</summary>
    internal static float BatterMaxExtra => RoadRules.OfNetwork.BatterMaxExtra;

    /// <summary>How much the batter widens the release for a given divergence:
    /// nothing at all until <see cref="BatterThreshold"/>, then
    /// <see cref="BatterPerMetre"/> per metre beyond it, never more than
    /// <see cref="BatterMaxExtra"/>. The one owner of what the terrain writer does (docs/OWNERS.md).</summary>
    // Inlined (the game's runtime calls it otherwise): asked for every road point at every vertex the writer fits.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static float BatterExtra(float divergence) =>
        BatterExtra(divergence, BatterPerMetre, BatterThreshold, BatterMaxExtra);

    /// <summary><see cref="BatterExtra(float)"/> with the batter parameters already read from the active rules.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static float BatterExtra(float divergence, float batterPerMetre, float batterThreshold, float batterMaxExtra) =>
        Mathf.Min(batterMaxExtra, batterPerMetre * Mathf.Max(0f, divergence - batterThreshold));

    /// <summary>
    /// The divergence the batter widens for: how far the ground stands ABOVE
    /// the road, so a trench and nothing else, clamped to the most the writer
    /// can actually move the ground (<see cref="RoadConstants.TerrainDeltaMax"/>).
    /// Past that the delta is clamped anyway, so a wider release buys nothing,
    /// and leaving it unbounded makes the influence radius unbounded. Fill gets
    /// nothing: a road built up on fill is not walled in, and widening a fill
    /// on a sidehill fans an apron across the slope.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static float BatterDivergence(float roadHeight, float ground) =>
        Mathf.Min(Mathf.Max(0f, ground - roadHeight), RoadConstants.TerrainDeltaMax);

    /// <summary>How far from a road point's centre its levelling can reach:
    /// the half-width, the blend margin, and the widest batter.</summary>
    internal static float MaxInfluenceRadius(float roadWidth) =>
        roadWidth * 0.5f + RoadConstants.TerrainBlendMargin + BatterExtra(RoadConstants.TerrainDeltaMax);

    /// <summary>How far a road point can reach into a zone's terrain, for the
    /// zone gather: <see cref="FitReach(float, float)"/> with the widest fill spread (fill spread + raised-ridge shoulder
    /// share the <see cref="RoadEarthworkNoise.FillSpreadMax"/> budget so zone reach never grows).</summary>
    internal static float GatherRadius(float roadWidth) =>
        FitReach(roadWidth, RoadEarthworkNoise.FillSpread > 0f ? RoadEarthworkNoise.FillSpreadMax : 0f);

    /// <summary>Whether far road points are passed over before their noise and batter are worked out: always, in the game
    /// and the unit suite alike; a test turns it off for the cull's reference (every point judged in full).</summary>
    internal static bool CullFarPoints => RoadRules.OfNetwork.CullFarPoints;

    /// <summary>
    /// The road surface height at a vertex, from the road points within reach.
    /// The points sit on the centreline, so the surface is fitted as a LINE
    /// along the road (weighted least squares, the blend weights) and read
    /// at the vertex. A weighted mean would do mid-road,
    /// where the points lie on both sides of the vertex, but at a road end
    /// every point lies on one side: on a slope the mean of their heights is
    /// the height some way back along the road, and the terrain at the end,
    /// and for the blend margin beyond it, came out on a shelf. The fit
    /// follows the road's own gradient through the end instead.
    ///
    /// Past a road's end (every point that reaches the vertex on one side of it along the road) the line's direction and
    /// gradient are the road's own last stretch: every point within the reach any point's blend can have
    /// (<see cref="Reaches"/>, the cull's reach), weighted alike. Only the end point's blend reaches far past an end: 3 m past
    /// an end on a 50 % plane, with points a metre apart, the fit had that one point and read no gradient, the terrain
    /// stood 0.75 m off the plane (half its 1.5 m at the blend there). The level along that line is still the
    /// blend-weighted one. An append rewrites every vertex its points reach so (<see cref="ModifyVertexHeights"/>'s
    /// incremental write), as a full write would. Mid-road, points on both sides, the fit is the blend-weighted line as
    /// before. Inside a location's footprint (bounded) the stretch is the points that reach it.
    ///
    /// The sums gathered below are the ones a plane fit would need, but they
    /// are used to find the road's direction, not to fit a plane: the height
    /// is regressed along that direction alone and the gradient across the
    /// road is zero by construction. See FitHeightAtVertex, which explains why
    /// a free plane fit was tried and abandoned.
    /// </summary>
    /// <param name="bounded">Inside a location's footprint: each point reaches its half width and
    /// <see cref="RoadLocationEntry.InsideMargin"/>, no further (no batter, noise or fill spread),
    /// so a road onto a location's landing never levels its entrance or its rocks.</param>
    private static BlendResult CalculateBlendedHeight(List<RoadSpatialGrid.RoadPoint> roadPoints, Vector2 vertexPos,
        float groundHere, float[]? fillExtra = null, bool bounded = false) =>
        BlendedHeight((t_fit ??= new FitPoints()).Set(roadPoints, fillExtra), vertexPos, groundHere, bounded);

    /// <summary><see cref="CalculateBlendedHeight"/> over road points laid out once (<see cref="FitPoints"/>): the one fit.</summary>
    /// <param name="only">Where given, the fit reads only these of the points (their indices, the first <paramref name="onlyCount"/>), in
    /// this order: a caller choosing the points near each vertex of one set laid out once.</param>
    private static BlendResult BlendedHeight(FitPoints roadPoints, Vector2 vertexPos, float groundHere, bool bounded = false,
        int[]? only = null, int onlyCount = 0, float[]? onlyDistSq = null, RoadRules? rules = null, bool allowShoulder = true)
    {
        // Weighted sums for the fit h = a + b*dx + c*dy, (dx, dy) relative to
        // the vertex, so a is the surface height at the vertex.
        var level = new FitSums();
        // The road's own last stretch, every point alike: the line past an end.
        var stretch = new FitSums();
        float maxBlend = 0f, faceWidth = 0f;
        int influencingPoints = 0;
        bool usedShoulder = false;
        // Snapshot network rules once per vertex instead of reading RoadRules.OfNetwork inside the per-point loop.
        RoadRules activeRules = rules ?? RoadRules.OfNetwork;
        // The widest margin any point can have, past its half width and fill spread: the noise at its widest and the
        // widest batter. A point farther than that is passed over before its noise (a Perlin sample) and batter are worked
        // out; the rest are judged exactly as before.
        bool cull = !bounded && activeRules.CullFarPoints;
        float batterPerMetre = activeRules.BatterPerMetre;
        float batterThreshold = activeRules.BatterThreshold;
        float batterMaxExtra = activeRules.BatterMaxExtra;
        float flatCoreRatio = activeRules.FlatCoreRatio;
        float noiseAmp = activeRules.FaceNoise;
        float noiseWidthVar = activeRules.FaceWidthVariation;
        // One pass over the points: the reach is judged once per point (Reaches: each point's reach worked out once per set,
        // FitPoints.Far).
        float[] px = roadPoints.X, py = roadPoints.Y, pw = roadPoints.W, ph = roadPoints.H, farSq = roadPoints.FarSq;
        bool[] levelled = roadPoints.Levelled, paintOnly = roadPoints.PaintOnly;
        float[]? fillExtra = roadPoints.Fill;
        float[]? shoulderExtra = allowShoulder ? roadPoints.Shoulder : null;
        double[] reachX = roadPoints.ReachX, reachY = roadPoints.ReachY;
        int reached = 0;
        int count = only != null ? onlyCount : roadPoints.Count;
        float vx = vertexPos.x, vy = vertexPos.y;

        for (int j = 0; j < count; j++)
        {
            int k = only != null ? only[j] : j;
            // A paint-only point (a waded ford) leaves the ground as it is; a staircase's cut is applied on its own, after the
            // road surface; a mound is levelled as road. Where a levelled road continues into a painted wade, the wade's
            // paint-only points continue that road's fitted surface (level and stretch, never raising maxBlend or
            // influencingPoints, so they still level nothing on their own), tapering the land road's fill smoothly onto the
            // natural wade bed instead of ending in a lip at the blend margin.
            bool isLevelled = levelled[k];
            if (!isLevelled && (bounded || !paintOnly[k]))
                continue;
            // (rp.p - vertexPos).sqrMagnitude, each part rounded where the vector and its square stored them.
            float ox = px[k] - vx, oy = py[k] - vy;
            float distSq = onlyDistSq != null ? onlyDistSq[j] : ox * ox + oy * oy;
            if (!bounded)
            {
                bool reaches = distSq < farSq[k];
                // The road's own last stretch: every point within the reach any point's blend can have, every one alike,
                // whether or not the far points are passed over (the cull changes no vertex). Inside a location: the points
                // that reach it (below).
                if (reaches)
                    stretch.Add(1.0, ox, oy, ph[k]);
                else if (cull)
                    continue;
            }
            // A road point standing well below the ground gets a wider
            // release, so the cut is walked out on a slope instead of ending
            // in a wall. The ground under the vertex stands in for the ground
            // under the point: they are metres apart, and this costs no query.
            float flatExtra = !bounded && shoulderExtra != null ? shoulderExtra[k] : 0f;
            float fill = fillExtra != null ? fillExtra[k] : 0f;
            if (flatExtra > 0f && fill + flatExtra > RoadEarthworkNoise.FillSpreadMax)
                fill = Mathf.Max(0f, RoadEarthworkNoise.FillSpreadMax - flatExtra);
            float margin = bounded ? RoadLocationEntry.InsideMargin
                         : RoadConstants.TerrainBlendMargin * roadPoints.MarginFactor(k, noiseAmp, noiseWidthVar)
                         + BatterExtra(BatterDivergence(ph[k], groundHere), batterPerMetre, batterThreshold, batterMaxExtra)
                         + fill;
            float influenceRadius = (pw[k] * 0.5f) + flatExtra + margin;
            float influenceRadiusSq = influenceRadius * influenceRadius;

            if (distSq < influenceRadiusSq)
            {
                float dist = Mathf.Sqrt(distSq);
                float pointBlend = RoadProfile.LevelBlend(dist, pw[k], margin, flatCoreRatio, flatExtra);
                if (pointBlend <= 0f)
                    continue;
                if (flatExtra > 0f) usedShoulder = true;
                double weight = pointBlend * pointBlend;
                double dx = ox;
                double dy = oy;
                level.Add(weight, dx, dy, ph[k]);
                if (bounded) stretch.Add(1.0, dx, dy, ph[k]);
                reachX[reached] = dx; reachY[reached] = dy; reached++;
                if (isLevelled)
                {
                    influencingPoints++;
                    if (pointBlend > maxBlend)
                    {
                        maxBlend = pointBlend;
                        faceWidth = RoadProfile.FaceWidth(pw[k], margin, flatCoreRatio);
                    }
                }
            }
        }

        // Past the road's end: every point reaching the vertex lies on one side of it along the road's own stretch.
        bool pastEnd = false;
        double lx = 1, ly = 0, lb = 0;
        if (influencingPoints > 0)
        {
            LineOf(stretch, out lx, out ly, out lb);
            double before = double.PositiveInfinity, after = double.NegativeInfinity;
            for (int n = 0; n < reached; n++)
            {
                double along = lx * reachX[n] + ly * reachY[n];
                if (along < before) before = along;
                if (along > after) after = along;
                if (before <= 0.0 && after >= 0.0) break;
            }
            pastEnd = before > 0.0 || after < 0.0;
            // Raised-ridge shoulder widening is lateral only: never lengthen a road longitudinally past its own end
            // (into a staircase end ring, bridge deck, or location entrance).
            if (pastEnd && usedShoulder)
                return BlendedHeight(roadPoints, vertexPos, groundHere, bounded, only, onlyCount, onlyDistSq, rules, allowShoulder: false);
        }
        double ux = 1, uy = 0, gradient = 0;
        float target = 0f;
        if (influencingPoints > 0 && level.W > 0)
        {
            if (pastEnd)
            {
                ux = lx; uy = ly; gradient = lb;
                double mx = level.X / level.W, my = level.Y / level.W, mh = level.H / level.W;
                target = (float)(mh - lb * (lx * mx + ly * my));
            }
            else
            {
                target = FitHeightAtVertex(level, level, out ux, out uy, out gradient);
            }
        }
        return new BlendResult
        {
            TargetHeight = target,
            MaxBlend = maxBlend,
            FaceWidth = faceWidth,
            InfluencingPoints = influencingPoints,
            LineX = ux, LineY = uy, Gradient = gradient
        };
    }

    /// <summary>
    /// Road points as the fit reads them (<see cref="BlendedHeight"/>), laid out flat once per set: each point's position,
    /// width, height, whether it is levelled, its fill spread, its reach (<see cref="Reaches"/>) and, once first asked, its
    /// noise's margin factor (<see cref="RoadEarthworkNoise.MarginFactor"/>). Under the game's Mono a list of road points
    /// read point by point copies each whole point, and the margin factor is a noise sample per point and vertex; read
    /// flat, and once per point for a set the writer fits at every vertex of a zone, the fit is the same to the bit.
    /// One per set of points, or a thread's own (<see cref="t_fit"/>) for a set fitted once.
    /// </summary>
    internal sealed class FitPoints
    {
        internal int Count;
        internal float[] X = new float[0], Y = new float[0], W = new float[0], H = new float[0], Far = new float[0], FarSq = new float[0];
        internal bool[] Levelled = new bool[0], PaintOnly = new bool[0];
        internal float[]? Fill;
        internal float[]? Shoulder;
        /// <summary>Room for the offsets of the points reaching a vertex (<see cref="BlendedHeight"/>).</summary>
        internal double[] ReachX = new double[0], ReachY = new double[0];
        private float[] m_margin = new float[0];
        private bool[] m_marginKnown = new bool[0];

        internal static FitPoints Of(List<RoadSpatialGrid.RoadPoint> points, float[]? fill, float[]? shoulder = null) => new FitPoints().Set(points, fill, shoulder);

        private void EnsureCapacity(int n)
        {
            if (X.Length < n)
            {
                int size = System.Math.Max(n, 2 * X.Length);
                X = new float[size]; Y = new float[size]; W = new float[size]; H = new float[size]; Far = new float[size]; FarSq = new float[size];
                Levelled = new bool[size]; PaintOnly = new bool[size]; ReachX = new double[size]; ReachY = new double[size];
                m_margin = new float[size]; m_marginKnown = new bool[size];
            }
        }

        internal FitPoints Set(List<RoadSpatialGrid.RoadPoint> points, float[]? fill, float[]? shoulder = null)
        {
            int n = points.Count;
            EnsureCapacity(n);
            float widest = WidestMargin();
            for (int k = 0; k < n; k++)
            {
                RoadSpatialGrid.RoadPoint rp = points[k];
                X[k] = rp.p.x; Y[k] = rp.p.y; W[k] = rp.w; H[k] = rp.h;
                Levelled[k] = rp.Levelled;
                PaintOnly[k] = rp.paintOnly;
                float extra = Mathf.Min(RoadEarthworkNoise.FillSpreadMax, (fill != null ? fill[k] : 0f) + (shoulder != null ? shoulder[k] : 0f));
                float far = FitReach(rp.w, extra, widest);
                Far[k] = far;
                FarSq[k] = far * far;
                m_marginKnown[k] = false;
            }
            Count = n;
            Fill = fill;
            Shoulder = shoulder;
            return this;
        }

        /// <summary>Lays out a planned piece's points directly without an intermediate <see cref="RoadSpatialGrid.RoadPoint"/> list.</summary>
        internal FitPoints Set(List<Vector2> points, List<float> heights, RoadSpatialGrid.PlannedPath? plan, float uniformWidth, float widestMargin)
        {
            int n = points.Count;
            EnsureCapacity(n);
            for (int k = 0; k < n; k++)
            {
                Vector2 p = points[k];
                float w = plan != null ? plan.WidthAt(k) : uniformWidth;
                X[k] = p.x; Y[k] = p.y; W[k] = w; H[k] = heights[k];
                Levelled[k] = true;
                PaintOnly[k] = false;
                float far = FitReach(w, 0f, widestMargin);
                Far[k] = far;
                FarSq[k] = far * far;
                m_marginKnown[k] = false;
            }
            Count = n;
            Fill = null;
            Shoulder = null;
            return this;
        }

        /// <summary>No points, the room kept: a set laid out a point at a time (<see cref="Add"/>).</summary>
        internal FitPoints Clear() { Count = 0; Fill = null; Shoulder = null; return this; }

        /// <summary>Lays out one more point, with no fill spread, as <see cref="Set"/> lays out each (the same fit to the bit):
        /// a set gathered as it is read (RoadSpatialGrid.SurfaceReader). Its index.</summary>
        internal int Add(in RoadSpatialGrid.RoadPoint rp)
        {
            int k = Count;
            if (X.Length <= k)
            {
                int size = System.Math.Max(16, 2 * X.Length);
                System.Array.Resize(ref X, size); System.Array.Resize(ref Y, size); System.Array.Resize(ref W, size);
                System.Array.Resize(ref H, size); System.Array.Resize(ref Far, size); System.Array.Resize(ref FarSq, size); System.Array.Resize(ref Levelled, size); System.Array.Resize(ref PaintOnly, size);
                System.Array.Resize(ref ReachX, size); System.Array.Resize(ref ReachY, size);
                System.Array.Resize(ref m_margin, size); System.Array.Resize(ref m_marginKnown, size);
            }
            X[k] = rp.p.x; Y[k] = rp.p.y; W[k] = rp.w; H[k] = rp.h;
            Levelled[k] = rp.Levelled;
            PaintOnly[k] = rp.paintOnly;
            float far = FitReach(rp.w, 0f, WidestMargin());
            Far[k] = far;
            FarSq[k] = far * far;
            m_marginKnown[k] = false;
            Count = k + 1;
            return k;
        }

        /// <summary>The point's <see cref="RoadEarthworkNoise.MarginFactor"/>, worked out the first time it is asked.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal float MarginFactor(int k) =>
            MarginFactor(k, RoadEarthworkNoise.Amplitude, RoadEarthworkNoise.WidthVariation);

        /// <summary><see cref="MarginFactor(int)"/> with noise parameters already read from the active rules.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal float MarginFactor(int k, float amplitude, float widthVariation)
        {
            if (!m_marginKnown[k])
            {
                m_margin[k] = RoadEarthworkNoise.MarginFactor(new Vector2(X[k], Y[k]), amplitude, widthVariation);
                m_marginKnown[k] = true;
            }
            return m_margin[k];
        }
    }

    /// <summary>A thread's own <see cref="FitPoints"/>, for a set of points fitted once (<see cref="CalculateBlendedHeight"/>),
    /// so the hot path allocates nothing.</summary>
    [System.ThreadStatic] private static FitPoints? t_fit;

    /// <summary>A thread's own reader of a road's height as it will stand (<see cref="RoadHeightNear"/>).</summary>
    [System.ThreadStatic] private static RoadSpatialGrid.SurfaceReader? t_storedSurface;

    /// <summary>The widest margin any road point can have past its half width and fill spread: the noise at its widest and
    /// the widest batter (<see cref="Reaches"/>).</summary>
    internal static float WidestMargin(RoadRules rules) =>
        RoadConstants.TerrainBlendMargin * (1f + FloatBits.Abs(rules.FaceWidthVariation)) + Mathf.Max(0f, rules.BatterMaxExtra);

    private static float WidestMargin() => WidestMargin(RoadRules.OfNetwork);

    /// <summary>How far from a vertex a road point <paramref name="width"/> wide with <paramref name="fill"/> spread may enter its fit
    /// (<see cref="Reaches"/>, as <see cref="WrittenAt"/> fits it): a point farther off is left out of it.</summary>
    internal static float FitReach(float width, float fill = 0f) => FitReach(width, fill, WidestMargin());

    /// <summary><see cref="FitReach(float, float)"/> with the widest margin (<see cref="WidestMargin"/>) already worked out,
    /// for a caller judging many points at once.</summary>
    internal static float FitReach(float width, float fill, float widest) => (width * 0.5f + widest + Mathf.Max(0f, fill)) * 1.001f + 0.01f;

    /// <summary>Whether road point <paramref name="rp"/>, <paramref name="distSq"/> from a vertex squared, may reach it at all
    /// (<see cref="CullFarPoints"/>): within its half width, the widest margin any point can have (<paramref name="widest"/>:
    /// <see cref="WidestMargin"/>, worked out once by the caller) and its fill spread (<paramref name="fill"/>), with a little
    /// room for rounding (<see cref="FitReach(float, float)"/>).</summary>
    private static bool Reaches(in RoadSpatialGrid.RoadPoint rp, float distSq, float fill, float widest)
    {
        float far = FitReach(rp.w, fill, widest);
        return distSq < far * far;
    }


    /// <summary>Weighted sums of road points relative to a vertex, for <see cref="FitHeightAtVertex"/>.</summary>
    private struct FitSums
    {
        public double W, X, Y, XX, XY, YY, H, XH, YH;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public void Add(double weight, double dx, double dy, double h)
        {
            W += weight;
            X += weight * dx;
            Y += weight * dy;
            XX += weight * dx * dx;
            XY += weight * dx * dy;
            YY += weight * dy * dy;
            H += weight * h;
            XH += weight * dx * h;
            YH += weight * dy * h;
        }
    }

    /// <summary>
    /// The fitted road surface height at the vertex: the line along the road through <paramref name="line"/>'s points (its
    /// direction and gradient, <see cref="LineOf"/>), read at the vertex through <paramref name="level"/>'s weighted mean
    /// (mid-road both are the blend-weighted points; past a road's end the line is the road's own last stretch,
    /// <see cref="CalculateBlendedHeight"/>).
    ///
    /// This is a LINE fit along the road, not a plane fit. The points are the
    /// road's centreline, so the surface is one-dimensional: the second-moment
    /// sums (sxx, sxy, syy) are here only to find the points' principal
    /// direction, which is the road direction; the height is then regressed on
    /// the offset along that direction alone, and the gradient ACROSS the road
    /// is zero by construction, which keeps the cross-section level.
    ///
    /// A free plane fit was tried and abandoned: on a bend the lateral offset
    /// of the centreline grows with distance in the same way the ramp's lift
    /// does, and the plane attributed the one to the other, tilting the road
    /// sideways by as much as the clamp allows. Nothing below fits a plane.
    ///
    /// The ridge (a prior spread of HeightFitRidgeMetres) keeps the gradient
    /// defined for a single point or two nearly coincident ones, and the clamp
    /// bounds it.
    /// </summary>
    private static float FitHeightAtVertex(in FitSums level, in FitSums line, out double ux, out double uy, out double b)
    {
        LineOf(line, out ux, out uy, out b);
        double mx = level.X / level.W, my = level.Y / level.W, mh = level.H / level.W;
        double ms = ux * mx + uy * my; // mean offset along the road, from the vertex
        return (float)(mh - b * ms);
    }

    /// <summary>The line along the road through <paramref name="sums"/>' points (<see cref="FitHeightAtVertex"/>): its
    /// direction (<paramref name="ux"/>, <paramref name="uy"/>, the points' principal direction) and its gradient
    /// <paramref name="b"/> along it; any direction and no gradient where there are none.</summary>
    private static void LineOf(in FitSums sums, out double ux, out double uy, out double b)
    {
        ux = 1; uy = 0; b = 0;
        double sw = sums.W;
        if (!(sw > 0)) return;
        double mx = sums.X / sw, my = sums.Y / sw, mh = sums.H / sw;
        double cxx = sums.XX - sw * mx * mx;
        double cxy = sums.XY - sw * mx * my;
        double cyy = sums.YY - sw * my * my;
        double cxh = sums.XH - sw * mx * mh;
        double cyh = sums.YH - sw * my * mh;

        // Principal direction of the 2x2 weighted covariance (largest eigenvalue).
        double half = 0.5 * (cxx + cyy);
        double diff = 0.5 * (cxx - cyy);
        double root = System.Math.Sqrt(diff * diff + cxy * cxy);
        if (root >= 1e-12)
        {
            // Eigenvector of the largest eigenvalue half + root.
            ux = cxy;
            uy = (half + root) - cxx;
            if (System.Math.Abs(ux) + System.Math.Abs(uy) < 1e-12) { ux = 1; uy = 0; }
            double len = System.Math.Sqrt(ux * ux + uy * uy);
            ux /= len; uy /= len;
        }
        // else isotropic or a single point: any direction

        // Regress height on the offset s along that direction (centred sums project linearly).
        double css = ux * ux * cxx + 2 * ux * uy * cxy + uy * uy * cyy;
        double csh = ux * cxh + uy * cyh;
        double ridge = sw * RoadConstants.HeightFitRidgeMetres * RoadConstants.HeightFitRidgeMetres;
        b = csh / (css + ridge);
        double limit = RoadConstants.HeightFitMaxGradient;
        if (b > limit) b = limit; else if (b < -limit) b = -limit;
    }

    /// <summary>No paint on ground more than this many metres below the road surface, as set (RoadRules.PaintBelow, the
    /// network's record: RoadRules.OfNetwork); 0 turns it off.</summary>
    internal static float PaintBelow => RoadRules.OfNetwork.PaintBelow;

    /// <summary>
    /// No paint on a vertex whose ground stands more than this many metres above or below a vertex it shares a cell of the
    /// terrain mesh with. The game spreads a vertex's paint over the cells round it, so a painted vertex at the top or the
    /// foot of a face stretches the road's texture over the whole face: down a staircase's cut into the side of its road,
    /// or a high fill's side. The road's own surface never changes this much within a metre. As set (RoadRules.PaintFace, the network's record: RoadRules.OfNetwork; tests vary it); 0 turns
    /// it off.
    /// </summary>
    internal static float PaintFace => RoadRules.OfNetwork.PaintFace;

    /// <summary>The ground height under a paint cell once levelled: the compiler's deltas over the ground the writer levels
    /// it from (<see cref="WriterBase"/>), so in a location's footprint the ground it leaves, not the heights the write was
    /// handed (natural ground where the location's objects did not stand yet). With exact paint a cell is centred on its own
    /// vertex, as vanilla reads it.</summary>
    private static float LevelledCellHeight(TerrainContext context, int vx, int vy)
    {
        if (vx >= context.GridSize || vy >= context.GridSize) return float.NaN;
        int i = vy * context.GridSize + vx;
        return WriterBase(context, i) + context.TerrainComp.m_levelDelta[i] + context.TerrainComp.m_smoothDelta[i];
    }

    /// <summary>Whether the vertex, at levelled height <paramref name="ground"/>, is on a face: a vertex it shares a mesh
    /// cell with stands more than <see cref="PaintFace"/> off it.</summary>
    private static bool OnAFace(TerrainContext context, int vx, int vy, float ground, System.Func<int, int, float>? shared = null)
    {
        if (!(PaintFace > 0f)) return false;
        for (int y = shared != null ? vy - 1 : Mathf.Max(0, vy - 1); y <= (shared != null ? vy + 1 : Mathf.Min(context.GridSize - 1, vy + 1)); y++)
            for (int x = shared != null ? vx - 1 : Mathf.Max(0, vx - 1); x <= (shared != null ? vx + 1 : Mathf.Min(context.GridSize - 1, vx + 1)); x++)
                if (FloatBits.Abs((shared != null ? shared(x, y) : LevelledCellHeight(context, x, y)) - ground) > PaintFace)
                    return true;
        return false;
    }

    /// <summary>Paint's ground facts on a shared border: the network's finished ground, not one zone's compiler or a
    /// neighbour list clipped at its edge. The road-only surface excludes cuts as the writer's RoadDeltas do. The seam
    /// uses the same kept ground and fade as the writer.</summary>
    private static System.Func<int, int, float> SharedPaintHeight(bool roadSurface, FinishedZones zones, KeptGround kept, RoadRules rules)
    {
        var world = WorldGenerator.instance;
        float Natural(int x, int z) => NaturalGround.UnderTheWriter(x, z, world);
        var finished = FinishedGround(Natural, roadSurface, zones, rules);
        return (x, z) =>
        {
            var vertex = new Vector2(x, z);
            float seam = NetworkCutoff.SeamWeight(vertex, out Vector2s zone);
            float h = finished(x, z);
            if (seam >= 1f) return h;
            float baseHeight = BaseGround(vertex, Natural, out _);
            return baseHeight + Faded(kept.DeltaAt(zone, vertex) ?? 0f, seam, h - baseHeight);
        };
    }

    /// <summary>How strongly a road point paints the texel at <paramref name="texel"/>, before anything that keeps paint off it: the
    /// shared cross-section profile, solid in the core and fading out strictly inside the levelled footprint (unpainted verge).
    /// From the road point itself, not its snapped vertex; the cell is centred on its vertex the way vanilla reads a paint cell
    /// (Heightmap.WorldToVertexMask). The game's grass test reads the same texel for the cell half a cell toward +x/+z
    /// (Heightmap.IsCleared), so the texel takes the stronger of the profile at its vertex and at that cell's middle: grass is
    /// kept off the painted road on its -x/-z side too.</summary>
    private static float PaintGiven(in RoadSpatialGrid.RoadPoint road, Vector2 texel, float scale) =>
        Mathf.Max(RoadProfile.PaintStrength(Vector2.Distance(texel, road.p), road.w),
            RoadProfile.PaintStrength(Vector2.Distance(texel + new Vector2(0.5f * scale, 0.5f * scale), road.p), road.w));

    /// <summary>Paint the road into the compiler; returns how many of its texels were written. The one owner of the painted edge and footprint of a road (docs/OWNERS.md).</summary>
    /// <param name="roadDeltas">Per vertex, the level delta the road's own earthwork asks for
    /// (<see cref="ModificationStats.RoadDeltas"/>).</param>
    /// <param name="walks">The walking pieces laid round the zone (StructurePlans.LaidWalksNear): the ground under each is
    /// painted as a road's core is (<see cref="PaintUnderWalks"/>), so the game's grass is kept off it.</param>
    /// <param name="within">Only the texels it holds true for are painted; null for all.</param>
    private static int ApplyRoadPaint(List<RoadSpatialGrid.RoadPoint> roadPoints, TerrainComp terrainComp,
        float[] roadDeltas, TerrainContext context, IReadOnlyList<StairSupport.Walk> walks, RoadRules rules, bool[]? within = null)
    {
        Heightmap hmap = terrainComp.m_hmap;
        if (hmap == null)
            return 0;
        int gridSize = terrainComp.m_width + 1;
        // Every point is asked and each texel takes the strongest paint any of them gives it, then is painted once: the
        // road's cross-section (PaintStrength) out to its edge wherever the road is, whatever the points' spacing or
        // order. Painting a texel once per point blended the points' strengths together, and skipping points that fell
        // in an already painted 1.5 m cell left a texel on the fade only the paint of a point up to 1.5 m away, so the
        // edge faded early or not at all depending on which points the zone met first.
        var strongest = new float[gridSize * gridSize];
        Vector3 terrainPos = hmap.transform.position;
        float scale = hmap.m_scale;
        bool seamNear = NetworkCutoff.SeamNear(ZoneSystem.GetZone(terrainPos));
        System.Func<int, int, float>? sharedGround = null, sharedDeck = null, sharedAt = null;
        float Shared(System.Func<int, int, float> read, int x, int y) => read(
            Mathf.RoundToInt(terrainPos.x + (x - terrainComp.m_width / 2) * scale),
            Mathf.RoundToInt(terrainPos.z + (y - terrainComp.m_width / 2) * scale));

        foreach (RoadSpatialGrid.RoadPoint roadPoint in roadPoints)
        {
            if (!roadPoint.Painted) continue;
            Vector3 worldPos = new Vector3(roadPoint.p.x, 0f, roadPoint.p.y);
            Vector3 localPos = worldPos - terrainPos;
            int halfWidth = (terrainComp.m_width + 1) / 2;
            int centerX = Mathf.FloorToInt(localPos.x / scale + 0.5f) + halfWidth;
            int centerY = Mathf.FloorToInt(localPos.z / scale + 0.5f) + halfWidth;
            // Paint is held against the road's levelled surface under the road
            // point, not the point's stored height: where two roads meet the
            // levelling blends them, and the higher road's surface sits below
            // its own stored height, which would break its paint at the join.
            // The road's surface, not the ground left there: a staircase beside
            // its road cuts into the road's side, and held to the cut's floor
            // the paint ran up the face from it.
            float deck = roadPoint.h;
            bool clamped = false;
            if (PaintBelow > 0f && centerX >= 0 && centerY >= 0 && centerX < gridSize && centerY < gridSize)
            {
                int centre = centerY * gridSize + centerX;
                float centreDelta = !float.IsNaN(roadDeltas[centre]) ? roadDeltas[centre] : terrainComp.m_levelDelta[centre];
                // When Valheim's +/-8 m terrain delta cap stops earthworks from reaching the road's height
                // on a cliff edge beside a ridge top (e.g. (5772.7, 5635.6)), hold paint to roadPoint.h
                // rather than the clamped cliff height so cobblestone does not drape down the cliff face;
                // where the entire road surface itself sits at the clamped height (no neighbour near roadPoint.h),
                // keep the actual clamped deck so the road core stays painted.
                bool atCap = centreDelta >= RoadConstants.TerrainDeltaMax - 0.05f
                    || centreDelta <= RoadConstants.TerrainDeltaMin + 0.05f;
                if (atCap)
                {
                    for (int dir = 0; dir < 4 && !clamped; dir++)
                    {
                        int nx = centerX + (dir == 0 ? 1 : dir == 1 ? -1 : 0);
                        int ny = centerY + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                        if (nx < 0 || ny < 0 || nx >= gridSize || ny >= gridSize) continue;
                        int ni = ny * gridSize + nx;
                        float nh = LevelledCellHeight(context, nx, ny);
                        if (!float.IsNaN(roadDeltas[ni]))
                            nh += roadDeltas[ni] - terrainComp.m_levelDelta[ni];
                        if (FloatBits.Abs(nh - roadPoint.h) <= PaintBelow)
                            clamped = true;
                    }
                }
                if (!clamped)
                {
                    deck = LevelledCellHeight(context, centerX, centerY);
                    if (!float.IsNaN(roadDeltas[centre]))
                        deck += roadDeltas[centre] - terrainComp.m_levelDelta[centre];
                }
            }
            
            float radius = roadPoint.w * 0.5f;
            float radiusInVertices = radius / scale;
            // With exact distances the disc can reach one vertex further on
            // the side the snap moved away from.
            int radiusCeil = Mathf.CeilToInt(radiusInVertices) + 1;
            
            for (int dy = -radiusCeil; dy <= radiusCeil; dy++)
            {
                for (int dx = -radiusCeil; dx <= radiusCeil; dx++)
                {
                    int vx = centerX + dx;
                    int vy = centerY + dy;
                    
                    if (vx < 0 || vy < 0 || vx >= gridSize || vy >= gridSize)
                        continue;
                    
                    Vector2 paintPosition = new Vector2(
                        terrainPos.x + (vx - halfWidth) * scale,
                        terrainPos.z + (vy - halfWidth) * scale);
                    // The cheap tests first, the footprint and ground reads only for a texel this point can still raise:
                    // every texel keeps the strongest paint any point gives it, so the order changes nothing painted.
                    float blendFactor = PaintGiven(roadPoint, paintPosition, scale) * (seamNear ? NetworkCutoff.SeamWeight(paintPosition) : 1f);
                    if (blendFactor <= 0f)
                        continue;
                    int index = vy * gridSize + vx;
                    if (within != null && !within[index]) continue;
                    if (blendFactor <= strongest[index])
                        continue;
                    // Inside a footprint only a road into that location paints, where no other location's footprint lies,
                    // and never directly underneath the placed location's own built pieces or kept masonry/rocks.
                    if (RoadLocationProtection.Contains(paintPosition))
                    {
                        if (!(roadPoint.intoLocation && RoadLocationProtection.Admits(paintPosition, roadPoint.location))) continue;
                        if (PlacedLocations.TryGetReady(roadPoint.location, out PlacedLocation placed)
                            && RoadNetworkGenerator.UnderLocationBody(placed, paintPosition)) continue;
                    }
                    bool border = vx == 0 || vy == 0 || vx == gridSize - 1 || vy == gridSize - 1;
                    System.Func<int, int, float>? shared = null;
                    float surface = deck;
                    if (border)
                    {
                        if (sharedGround == null)
                        {
                            // One read of the network's zones and the kept ground for both: the same facts either way.
                            var zones = new FinishedZones();
                            var kept = new KeptGround();
                            sharedGround = SharedPaintHeight(roadSurface: false, zones, kept, rules);
                            sharedDeck = SharedPaintHeight(roadSurface: true, zones, kept, rules);
                            sharedAt = (x, y) => Shared(sharedGround, x, y);
                        }
                        shared = sharedAt;
                        surface = clamped ? roadPoint.h : Shared(sharedDeck!, centerX, centerY);
                    }
                    float ground = shared != null ? shared(vx, vy) : LevelledCellHeight(context, vx, vy);
                    if (PaintBelow > 0f && FloatBits.Abs(surface - ground) > PaintBelow)
                        continue;
                    if (OnAFace(context, vx, vy, ground, shared))
                        continue;

                    if (blendFactor > strongest[index]) strongest[index] = blendFactor;
                }
            }
        }
        // Full-width threshold paint right across met stair landing and bridge/viaduct entrance mouths
        // so road paving meets the full 4 m entrance evenly without unpainted corner gaps when the road turns.
        System.Func<int, int, float> groundAt = (x, y) =>
        {
            bool border = x == 0 || y == 0 || x == gridSize - 1 || y == gridSize - 1;
            if (!border) return LevelledCellHeight(context, x, y);
            if (sharedGround == null)
            {
                var zones = new FinishedZones();
                var kept = new KeptGround();
                sharedGround = SharedPaintHeight(roadSurface: false, zones, kept, rules);
                sharedDeck = SharedPaintHeight(roadSurface: true, zones, kept, rules);
                sharedAt = (sx, sy) => Shared(sharedGround, sx, sy);
            }
            return sharedAt!(x, y);
        };
        System.Func<int, int, System.Func<int, int, float>?> sharedFor = (x, y) =>
            (x == 0 || y == 0 || x == gridSize - 1 || y == gridSize - 1) ? sharedAt : null;
        PaintEntranceThresholds(walks, roadPoints, strongest, context, seamNear, groundAt, sharedFor);
        // The walks' own natural paint, per texel, apart from the road's (PaintUnderWalks).
        float[]? cleared = walks.Count > 0 ? new float[strongest.Length] : null;
        // The ground under a texel as the road's paint reads it: a shared border row's the network's finished ground.
        PaintUnderWalks(walks, strongest, cleared, context, seamNear, groundAt);
        int painted = 0;
        for (int index = 0; index < strongest.Length; index++)
        {
            float blendFactor = strongest[index];
            float clear = cleared != null ? cleared[index] : 0f;
            if (!(blendFactor > 0f) && !(clear > 0f) || within != null && !within[index]) continue;
            // Where nothing is painted yet, what the ground shows: another peer that took paint away here leaves the compiler its colour.
            Color currentColor = terrainComp.m_modifiedPaint[index]
                ? terrainComp.m_paintMask[index]
                : hmap.GetPaintMask(index % gridSize, index / gridSize);
            float alpha = currentColor.a;
            Color newColor = currentColor;
            if (blendFactor > 0f)
            {
                newColor = Color.Lerp(currentColor, Heightmap.m_paintMaskPaved, blendFactor);
                newColor.a = alpha;
            }
            if (clear > 0f)
            {
                // The game's clear-vegetation paint, all four channels as Heightmap.PaintCleared lerps it; where the road
                // paints the texel too, the road's paint stays and only the vegetation mask is cleared.
                Color natural = Color.Lerp(newColor, Heightmap.m_paintMaskClearVegetation, clear);
                if (blendFactor > 0f) newColor.a = natural.a;
                else newColor = natural;
            }
            terrainComp.m_modifiedPaint[index] = true;
            terrainComp.m_paintMask[index] = newColor;
            painted++;
        }
        return painted;
    }

    /// <summary>
    /// Paints a clean full-width paved threshold strip immediately outside the free front/back entrance mouth of every laid
    /// stair landing, stair foot, or bridge/viaduct deck (<paramref name="walks"/>) that is met by a painted road
    /// (<paramref name="roadPoints"/>). Prevents circular road-point paint from pulling back unevenly across a 4 m entrance
    /// mouth when the road bends away or ends slightly off-centre, without ever painting deeper under decks/steps, outside the
    /// entrance width, on faces, below <see cref="PaintBelow"/>, or inside protected location bodies.
    /// </summary>
    private static void PaintEntranceThresholds(IReadOnlyList<StairSupport.Walk> walks, List<RoadSpatialGrid.RoadPoint> roadPoints,
        float[] strongest, TerrainContext context, bool seamNear, System.Func<int, int, float> groundAt,
        System.Func<int, int, System.Func<int, int, float>?> sharedFor)
    {
        if (walks.Count == 0 || roadPoints.Count == 0) return;
        var paintedRoads = new List<RoadSpatialGrid.RoadPoint>();
        for (int i = 0; i < roadPoints.Count; i++)
        {
            RoadSpatialGrid.RoadPoint rp = roadPoints[i];
            if (rp.Painted) paintedRoads.Add(rp);
        }
        if (paintedRoads.Count == 0) return;

        int gridSize = context.GridSize;
        Vector3 terrainPos = context.HeightmapPosition;
        float scale = context.VertexSpacing;
        int halfWidth = (context.TerrainComp.m_width + 1) / 2;
        float paintReach = RoadProfile.PaintEdge(RoadConstants.RoadWidth);
        const float lip = 0.25f;

        bool EdgeJoined(int skipIndex, Vector2 probe, float height)
        {
            for (int j = 0; j < walks.Count; j++)
            {
                if (j == skipIndex) continue;
                StairSupport.Walk o = walks[j];
                Vector2 d = probe - o.Back;
                float on = Vector2.Dot(d, o.Dir);
                float side = FloatBits.Abs(Vector2.Dot(d, o.Right));
                if (on >= -0.15f && on <= o.Depth + 0.15f && side <= o.Across * 0.5f + 0.15f
                    && StairLayout.Walkable(o.Walking(Mathf.Clamp(on, 0f, o.Depth)), height))
                    return true;
            }
            return false;
        }

        bool StrictlyUnderWalk(Vector2 q, float height)
        {
            for (int j = 0; j < walks.Count; j++)
            {
                StairSupport.Walk o = walks[j];
                Vector2 d = q - o.Back;
                float on = Vector2.Dot(d, o.Dir);
                float side = FloatBits.Abs(Vector2.Dot(d, o.Right));
                if (on > lip && on < o.Depth - lip && side < o.Across * 0.5f - 0.1f
                    && FloatBits.Abs(o.Walking(on) - height) <= PaintBelow + 1f)
                    return true;
            }
            return false;
        }

        var mouths = new List<(Vector2 edgeMid, Vector2 outDir, Vector2 rightDir, float halfAcross, float edgeHeight, bool met, bool intoLocation, Vector2 location)>();
        for (int i = 0; i < walks.Count; i++)
        {
            StairSupport.Walk walk = walks[i];
            float halfAcross = walk.Across * 0.5f;
            float sideMeet = halfAcross + RoadConstants.RoadWidth * 0.5f + 0.5f;
            for (int end = 0; end < 2; end++)
            {
                bool front = end == 0;
                Vector2 edgeMid = front ? walk.At(walk.Depth, 0f) : walk.Back;
                Vector2 outDir = front ? walk.Dir : -walk.Dir;
                Vector2 rightDir = walk.Right;
                float edgeHeight = walk.Walking(front ? walk.Depth : 0f);

                // Skip interior edges joined to another step, floor, or deck.
                if (EdgeJoined(i, edgeMid + outDir * 0.5f, edgeHeight)) continue;

                // Only paint when a painted road meets this entrance mouth at walkable height.
                bool met = false;
                bool intoLocation = false;
                Vector2 location = default;
                float bestMeetSq = float.PositiveInfinity;
                for (int r = 0; r < paintedRoads.Count; r++)
                {
                    RoadSpatialGrid.RoadPoint rp = paintedRoads[r];
                    Vector2 delta = rp.p - edgeMid;
                    float outDist = Vector2.Dot(delta, outDir);
                    if (outDist < -0.5f || outDist > RoadConstants.RoadWidth) continue;
                    float sideDist = FloatBits.Abs(Vector2.Dot(delta, rightDir));
                    if (sideDist > sideMeet) continue;
                    if (!StairLayout.Walkable(rp.h, edgeHeight)) continue;
                    float sq = delta.sqrMagnitude;
                    if (sq < bestMeetSq)
                    {
                        bestMeetSq = sq;
                        met = true;
                        intoLocation = rp.intoLocation;
                        location = rp.location;
                    }
                }
                mouths.Add((edgeMid, outDir, rightDir, halfAcross, edgeHeight, met, intoLocation, location));
            }
        }
        // Propagate road-met status across collinear sibling lanes of a 4 m wide stair/floor row so when a
        // road arrives off-centre toward one lane (at a staircase's top or foot), BOTH lanes receive
        // full-width threshold paint (while still respecting PaintBelow, OnAFace, and RoadLocationProtection guards).
        bool propagated = true;
        while (propagated)
        {
            propagated = false;
            for (int a = 0; a < mouths.Count; a++)
            {
                if (mouths[a].met) continue;
                var ma = mouths[a];
                for (int b = 0; b < mouths.Count; b++)
                {
                    if (!mouths[b].met) continue;
                    var mb = mouths[b];
                    if (Vector2.Dot(ma.outDir, mb.outDir) <= 0.99f) continue;
                    if (FloatBits.Abs(ma.edgeHeight - mb.edgeHeight) > 0.1f) continue;
                    Vector2 diff = mb.edgeMid - ma.edgeMid;
                    if (FloatBits.Abs(Vector2.Dot(diff, ma.outDir)) > 0.15f) continue;
                    if (FloatBits.Abs(Vector2.Dot(diff, ma.rightDir)) > ma.halfAcross + mb.halfAcross + 0.15f) continue;
                    mouths[a] = (ma.edgeMid, ma.outDir, ma.rightDir, ma.halfAcross, ma.edgeHeight, true, mb.intoLocation, mb.location);
                    propagated = true;
                    break;
                }
            }
        }
        for (int m = 0; m < mouths.Count; m++)
        {
            var (edgeMid, outDir, rightDir, halfAcross, edgeHeight, met, intoLocation, location) = mouths[m];
            if (!met) continue;

            // Bounding box of the outward threshold strip across the full entrance width.
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            foreach (float along in new[] { -lip, paintReach })
                foreach (float across in new[] { -halfAcross, halfAcross })
                {
                    Vector2 corner = edgeMid + outDir * along + rightDir * across;
                    if (corner.x < minX) minX = corner.x;
                    if (corner.x > maxX) maxX = corner.x;
                    if (corner.y < minZ) minZ = corner.y;
                    if (corner.y > maxZ) maxZ = corner.y;
                }
            int x0 = Mathf.Max(0, Mathf.FloorToInt((minX - terrainPos.x) / scale - 0.5f) + halfWidth);
            int x1 = Mathf.Min(gridSize - 1, Mathf.CeilToInt((maxX - terrainPos.x) / scale + 0.5f) + halfWidth);
            int y0 = Mathf.Max(0, Mathf.FloorToInt((minZ - terrainPos.z) / scale - 0.5f) + halfWidth);
            int y1 = Mathf.Min(gridSize - 1, Mathf.CeilToInt((maxZ - terrainPos.z) / scale + 0.5f) + halfWidth);

            for (int vy = y0; vy <= y1; vy++)
                for (int vx = x0; vx <= x1; vx++)
                {
                    var vertex = new Vector2(terrainPos.x + (vx - halfWidth) * scale, terrainPos.z + (vy - halfWidth) * scale);
                    Vector2 off = vertex - edgeMid;
                    float on = Vector2.Dot(off, outDir);
                    float side = FloatBits.Abs(Vector2.Dot(off, rightDir));
                    float bV = (on >= -lip && on <= paintReach && side <= halfAcross + 1e-3f)
                        ? RoadProfile.PaintStrength(Mathf.Max(0f, on), RoadConstants.RoadWidth) : 0f;

                    Vector2 offG = off + new Vector2(0.5f * scale, 0.5f * scale);
                    float onG = Vector2.Dot(offG, outDir);
                    float sideG = FloatBits.Abs(Vector2.Dot(offG, rightDir));
                    float bG = (onG >= 0f && onG <= paintReach && sideG <= halfAcross + 1e-3f)
                        ? RoadProfile.PaintStrength(onG, RoadConstants.RoadWidth) : 0f;

                    float blend = Mathf.Max(bV, bG) * (seamNear ? NetworkCutoff.SeamWeight(vertex) : 1f);
                    if (blend <= 0f) continue;
                    int index = vy * gridSize + vx;
                    if (blend <= strongest[index]) continue;
                    if (StrictlyUnderWalk(vertex, edgeHeight)) continue;
                    if (RoadLocationProtection.Contains(vertex))
                    {
                        if (!(intoLocation && RoadLocationProtection.Admits(vertex, location))) continue;
                        if (PlacedLocations.TryGetReady(location, out PlacedLocation placed)
                            && RoadNetworkGenerator.UnderLocationBody(placed, vertex)) continue;
                    }
                    float ground = groundAt(vx, vy);
                    if (PaintBelow > 0f && edgeHeight - ground > PaintBelow) continue;
                    if (OnAFace(context, vx, vy, ground, sharedFor(vx, vy))) continue;
                    strongest[index] = blend;
                }
        }
    }

    /// <summary>
    /// The ground under a structure's laid walking pieces (a staircase's steps, floors and fillers, a bridge's deck and end
    /// steps: StructurePlans.LaidWalksNear) takes the road's full paint, so the game keeps its grass off it as off a road
    /// (Heightmap.IsCleared: a texel paved over half clears the grass of the cell from its vertex half a cell toward
    /// +x/+z). A texel is painted where that grass cell's middle lies inside a piece's footprint, so the paint stays under
    /// the pieces (it shows only as the game spreads a vertex's paint into the cells round it, under the piece's edge), and
    /// only where the ground there stands no more than <see cref="PaintBelow"/> under the piece's underside, the road's own
    /// limit: under a piece held up off the ground the grass does not reach it, and paint there would show. Each texel
    /// keeps the strongest paint given it, the road's or this; the network's seam fades it as it fades a road's.
    /// With <paramref name="cleared"/> given, a texel takes the game's clear-vegetation paint instead (into
    /// <paramref name="cleared"/>, the strongest given it), in every biome; the road's paved paint is never the fallback.
    /// </summary>
    private static void PaintUnderWalks(IReadOnlyList<StairSupport.Walk> walks, float[] strongest, float[]? cleared, TerrainContext context,
        bool seamNear, System.Func<int, int, float> groundAt)
    {
        if (walks.Count == 0) return;
        if (cleared != null) LogNatural();
        int gridSize = context.GridSize;
        Vector3 terrainPos = context.HeightmapPosition;
        float scale = context.VertexSpacing;
        int halfWidth = gridSize / 2;
        foreach (StairSupport.Walk walk in walks)
        {
            var (minX, maxX, minZ, maxZ) = Bounds(walk);
            // A texel's grass cell's middle stands half a cell toward +x/+z of its vertex.
            int x0 = Mathf.Max(0, Mathf.FloorToInt((minX - terrainPos.x) / scale - 0.5f) + halfWidth);
            int x1 = Mathf.Min(gridSize - 1, Mathf.CeilToInt((maxX - terrainPos.x) / scale - 0.5f) + halfWidth);
            int y0 = Mathf.Max(0, Mathf.FloorToInt((minZ - terrainPos.z) / scale - 0.5f) + halfWidth);
            int y1 = Mathf.Min(gridSize - 1, Mathf.CeilToInt((maxZ - terrainPos.z) / scale - 0.5f) + halfWidth);
            for (int vy = y0; vy <= y1; vy++)
                for (int vx = x0; vx <= x1; vx++)
                {
                    var vertex = new Vector2(terrainPos.x + (vx - halfWidth) * scale, terrainPos.z + (vy - halfWidth) * scale);
                    Vector2 off = vertex + new Vector2(0.5f * scale, 0.5f * scale) - walk.Back;
                    float on = Vector2.Dot(off, walk.Dir), side = Vector2.Dot(off, walk.Right);
                    if (on < 0f || on > walk.Depth || FloatBits.Abs(side) > walk.Across / 2f) continue;
                    int index = vy * gridSize + vx;
                    float blend = seamNear ? NetworkCutoff.SeamWeight(vertex) : 1f;
                    float[] into = cleared ?? strongest;
                    if (!(blend > into[index])) continue;
                    if (PaintBelow > 0f && groundAt(vx, vy) < walk.Underside - PaintBelow) continue;
                    into[index] = blend;
                }
        }
    }

    private static bool s_naturalLogged;
    /// <summary>One line per session: under every walk the ground takes the clear-vegetation paint, in
    /// every biome, with no fallback to the road's paved paint.</summary>
    private static void LogNatural()
    {
        lock (typeof(RoadTerrainModifier))
        {
            if (s_naturalLogged) return;
            s_naturalLogged = true;
        }
        DevBuild.Say("[PAINT] under walks in every biome: clear-vegetation paint, nothing falls back to the paved paint");
    }

    /// <param name="roadPoints">Every road point the zone sees.</param>
    /// <param name="owed">Those of them this write was for.</param>
    private static void FinalizeTerrainMods(Vector2s zoneID, List<RoadSpatialGrid.RoadPoint> roadPoints, List<RoadSpatialGrid.RoadPoint> owed,
        ModificationStats stats, TerrainContext context)
    {
        // Texels actually written, not the dedupe cells: a zone whose road
        // points all lie just outside it fills the dedupe set without painting
        // a texel of its own, and counting that as a write saved and stamped
        // an empty compiler.
        int paintOps = stats.PaintedTexels;
        
        if (stats.VerticesModified > 0 || paintOps > 0 || stats.Cleared)
        {
            // Stamp only what was saved. TerrainComp.Save does nothing unless
            // this peer owns the compiler, and a stamp without the data behind
            // it would tell every later load that the zone already carries
            // its roads, so they would never be written again.
            if (SaveTerrain(context.TerrainComp))
            {
                Stamp(context.TerrainComp);
                LastWriteOutcome = WriteOutcome.Written;
            }
            else
            {
                LastWriteOutcome = WriteOutcome.SaveRefused;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                    $"Zone {zoneID}: the terrain compiler did not save (not ours to write?); " +
                    "left unstamped so the roads are written again");
            }
            DevBuild.Say(
                $"Zone {zoneID}: {stats.VerticesModified}/{stats.VerticesChecked} vertices modified, {paintOps} paint cells");
        }
        else
        {
            // Nothing to write is the writer's verdict, not a write lost on its way: the zone's road terrain is final for
            // this network, so it is stamped with nothing saved (AppliedVersionHash) and no load, sweep or bake writes it
            // again until the network changes. The caller (ApplyPendingTerrain) writes only a compiler this peer owns.
            // Unstamped, a zone the roads only brush was written again on every load, and a staircase's cuts on ground
            // already low enough every 2 s.
            Stamp(context.TerrainComp);
            LastWriteOutcome = WriteOutcome.NothingToWrite;
            // A point just outside the zone reaches into it only faintly, so a
            // zone whose points all lie outside it can have nothing to change.
            // Only a point this write was for, INSIDE the zone, that changed
            // nothing is suspicious (a staircase's cut on ground already low
            // enough is not, nor is a road the zone carries already).
            int inside = owed.FindAll(rp => !rp.cutOnly && IsInside(zoneID, rp)).Count;
            if (roadPoints.Count == 0)
                DevBuild.Say(
                    $"Zone {zoneID}: no road, and its laid walks stand off its ground: nothing to paint");
            else if (inside > 0)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                    $"Zone {zoneID}: {inside} road points but 0 vertices matched! Coordinate mismatch?");
            else if (owed.Exists(rp => !rp.cutOnly))
                DevBuild.Say(
                    $"Zone {zoneID}: its {owed.Count} road points to write lie outside it and change nothing in it");
        }
    }

    private static bool IsInside(Vector2s zoneID, RoadSpatialGrid.RoadPoint rp)
    {
        Vector3 zonePos = ZoneSystem.GetZonePos(zoneID);
        return FloatBits.Abs(rp.p.x - zonePos.x) <= RoadConstants.HalfZoneSize &&
            FloatBits.Abs(rp.p.y - zonePos.z) <= RoadConstants.HalfZoneSize;
    }

    /// <summary>
    /// Save the compiler's arrays into its ZDO, and say whether they are
    /// there. The game's Save returns without a word when this peer does not
    /// own the compiler; its data is then whatever it was before.
    /// </summary>
    internal static bool SaveTerrain(TerrainComp terrainComp)
    {
        ZNetView? view = terrainComp.m_nview;
        if (view == null || !view.IsValid() || !view.IsOwner())
            return false;
        terrainComp.Save();
        return view.GetZDO().GetByteArray(ZDOVars.s_TCData) != null;
    }
}
