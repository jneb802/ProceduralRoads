using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The walk from a road's end at a placed Location to its entrance, kept clear of rock. A road
/// kept at a Location's ring (RoadNetworkGenerator's ring rungs) or laid onto its fallback landing ends short of the entrance;
/// rock between the two (a Mistlands boulder the road's own boxes only carved its width through) left the road ending at a
/// wall. Each such end gets one <see cref="Corridor"/>: a straight walk from the end to the nearest of the Location's entrance
/// landings (PlacedLocation.EntranceTargets) where the ground itself does not stand between a player's eye at the end and one
/// at the landing (earth in the way is acceptable, rock less so; read on the Location's own
/// ground, PlacedLocation.Ground, a player's height over it, RoadRockPolicy.PlayerHeight; no slope test, the ground is left as
/// the game made it), else only as far as its ring (the end already within the ring: none).
/// It is as wide as what ends there: the road's width, or a staircase's (RoadStairRuns.WidthOf), so a 2 m and a 4 m kit alike.
/// The rock pass reads it as more walker's boxes (<see cref="AddBoxes"/>, from RockClearances.Near: the live pass and the server
/// bake alike, RoadRockProbe.RunPass), each a road box's shape over the ground the carve grounds on, on an approach to the
/// Location (RockClearance.KeepsLocationRocks): its own parts are kept (LocationPrefabLevelling.IsPart), any other rock is carved
/// or removed by the one carve (RoadRockCarve). Recorded where the arrival is laid (RoadNetworkGenerator), saved with the network:
/// the end a road arrived on and its rung are the generation's, not in the saved roads. Off, nothing is recorded, saved or read.
/// </summary>
public static class WalkOn
{
    /// <summary>One walk kept clear of rock: from a road's end to where it is walked to, <see cref="Width"/> wide, at the placed
    /// Location centred at <see cref="Location"/>. <see cref="ToEntrance"/>: it reaches an entrance's landing (else only its ring).</summary>
    public readonly struct Corridor
    {
        public readonly Vector2 From, To, Location;
        public readonly float Width;
        public readonly bool ToEntrance;
        public Corridor(Vector2 from, Vector2 to, float width, Vector2 location, bool toEntrance)
        {
            From = from; To = to; Width = width; Location = location; ToEntrance = toEntrance;
        }
        public float Length => Vector2.Distance(From, To);
    }


    private static readonly object s_gate = new();
    /// <summary>The corridors in the order recorded, each with the island hidden while it builds that recorded it (CrossIslandReads.Hide),
    /// else 0: one such island's are seen by its own worker alone until its show makes them everyone's (<see cref="FoldStaged"/>).</summary>
    private static readonly List<(Corridor corridor, int island)> s_corridors = new();
    private static volatile int s_overlayActive;
    [ThreadStatic] private static Corridor[]? t_overlay;
    private static Corridor[]? ActiveOverlay => s_overlayActive > 0 ? t_overlay : null;

    /// <summary>
    /// Installs a thread-scoped walk-on corridor overlay from a client planning snapshot so <see cref="FromNear"/>,
    /// <see cref="AnyNear"/>, and <see cref="All"/> respect un-synced server walk-on corridors without mutating
    /// <see cref="s_corridors"/>. Always restores on dispose.
    /// </summary>
    internal static IDisposable UsePlanningOverlay(IReadOnlyList<SnapshotSpan> spans)
    {
        var list = new List<Corridor>(spans.Count);
        for (int i = 0; i < spans.Count; i++)
        {
            SnapshotSpan s = spans[i];
            var from = new Vector2(s.FromX, s.FromZ);
            var to = new Vector2(s.ToX, s.ToZ);
            if (!ManualRoadDraft.IsFinite(from.x) || !ManualRoadDraft.IsFinite(from.y)
                || !ManualRoadDraft.IsFinite(to.x) || !ManualRoadDraft.IsFinite(to.y)) continue;
            float width = s.Width > 0f && ManualRoadDraft.IsFinite(s.Width) ? s.Width : RoadConstants.RoadWidth;
            list.Add(new Corridor(from, to, width, to, toEntrance: true));
        }
        IDisposable round = GoesRound.Using(GoesRound.Part.WalkOns, spans);
        Corridor[]? previous = t_overlay;
        t_overlay = list.Count > 0 ? list.ToArray() : Array.Empty<Corridor>();
        System.Threading.Interlocked.Increment(ref s_overlayActive);
        return new Undoing(() =>
        {
            round.Dispose();
            t_overlay = previous;
            System.Threading.Interlocked.Decrement(ref s_overlayActive);
        });
    }

    /// <summary>How far apart a corridor's boxes and its walk's readings stand: a road box's length
    /// (RockClearances.ClearanceHalfLength twice), so neighbouring boxes meet as a road's do.</summary>
    internal static float Step => 2f * RockClearances.ClearanceHalfLength;

    public static void Reset() { lock (s_gate) s_corridors.Clear(); }

    /// <summary>The corridors to Locations on <paramref name="on"/> are gone (RoadNetworkGenerator.KeepNetworkOff).</summary>
    internal static void ForgetOn(Func<Vector2, bool> on) { lock (s_gate) s_corridors.RemoveAll(c => on(c.corridor.Location)); }

    /// <summary>The corridors the hidden islands <paramref name="byTag"/> takes recorded go with them (RoadNetworkGenerator.ForgetNetworkOn).</summary>
    internal static void ForgetStaged(Func<int, bool> byTag) { lock (s_gate) s_corridors.RemoveAll(c => c.island != 0 && byTag(c.island)); }

    /// <summary>Hidden island <paramref name="tag"/>'s corridors in the order recorded, for its checkpoint (IslandImage).</summary>
    internal static void WriteIsland(System.IO.BinaryWriter w, int tag)
    {
        List<Corridor> mine;
        lock (s_gate) mine = s_corridors.FindAll(c => c.island == tag).ConvertAll(c => c.corridor);
        CheckpointCodec.WriteRecords(w, mine);
    }

    /// <summary>Hidden island <paramref name="tag"/>'s corridors read back (<see cref="WriteIsland"/>) where it has none.</summary>
    internal static void ReadIsland(System.IO.BinaryReader r, int tag)
    {
        var mine = CheckpointCodec.ReadRecords<Corridor>(r);
        lock (s_gate)
        {
            if (s_corridors.Exists(c => c.island == tag)) throw new InvalidOperationException($"island {tag} already has corridors");
            foreach (Corridor c in mine) s_corridors.Add((c, tag));
        }
    }

    /// <summary>A hidden island's corridors become everyone's, as one recorded in the open is: at its show, on the main thread.</summary>
    internal static void FoldStaged(int tag)
    {
        lock (s_gate)
            for (int i = 0; i < s_corridors.Count; i++)
                if (s_corridors[i].island == tag) s_corridors[i] = (s_corridors[i].corridor, 0);
    }

    /// <summary>The corridor from a road's end at <paramref name="end"/> (within <paramref name="within"/>) at the Location centred at
    /// <paramref name="location"/> is gone: that end was trimmed back to a junction (RoadNetworkGenerator.TrimSecondWaysIn).</summary>
    internal static void ForgetFrom(Vector2 location, Vector2 end, float within)
    {
        lock (s_gate) s_corridors.RemoveAll(c => (c.corridor.Location - location).sqrMagnitude < 1f && (c.corridor.From - end).sqrMagnitude <= within * within);
    }

    /// <summary>Whether a corridor at any Location starts from a road's end within <paramref name="within"/> of
    /// <paramref name="end"/>: that end walks on to the Location, it is no join between roads (RoadSpatialGrid.BendJoin). The
    /// starting-from reading of <see cref="ForgetFrom"/>.</summary>
    internal static bool FromNear(Vector2 end, float within)
    {
        float r2 = within * within;
        if (ActiveOverlay is { Length: > 0 } ov)
            for (int i = 0; i < ov.Length; i++)
                if ((ov[i].From - end).sqrMagnitude <= r2) return true;
        lock (s_gate) return s_corridors.Exists(c => (c.corridor.From - end).sqrMagnitude <= r2);
    }

    /// <summary>How many corridors are recorded, to take back to (<see cref="TakeBack"/>).</summary>
    internal static int Count { get { lock (s_gate) return s_corridors.Count; } }

    /// <summary>Returns the (Location, From) pairs recorded at or after <paramref name="count"/> so commit undo can forget them.</summary>
    internal static List<(Vector2 Location, Vector2 From)> AddedSince(int count)
    {
        lock (s_gate)
        {
            var added = new List<(Vector2, Vector2)>();
            for (int i = Math.Max(0, count); i < s_corridors.Count; i++)
                added.Add((s_corridors[i].corridor.Location, s_corridors[i].corridor.From));
            return added;
        }
    }

    /// <summary>The corridors recorded since there were <paramref name="count"/> taken back: a manual road refused after its
    /// landings were laid (RoadNetworkGenerator.AppendManualRoad). Main thread.</summary>
    internal static void TakeBack(int count)
    {
        lock (s_gate) if (s_corridors.Count > count) s_corridors.RemoveRange(count, s_corridors.Count - count);
    }

    /// <summary>Every corridor, in one order whatever order the islands laid them in (by Location, then end).</summary>
    public static List<Corridor> All
    {
        get
        {
            List<Corridor> all;
            var view = CrossIslandReads.Capture();
            lock (s_gate)
            {
                all = new List<Corridor>(s_corridors.Count);
                foreach (var (corridor, island) in s_corridors) if (view.Sees(island)) all.Add(corridor);
            }
            if (ActiveOverlay is { Length: > 0 } ov)
            {
                for (int i = 0; i < ov.Length; i++)
                {
                    Corridor k = ov[i];
                    bool dup = false;
                    for (int j = 0; j < all.Count; j++)
                        if ((all[j].From - k.From).sqrMagnitude <= 1f && (all[j].To - k.To).sqrMagnitude <= 1f) { dup = true; break; }
                    if (!dup) all.Add(k);
                }
            }
            all.Sort((a, b) => a.Location.x != b.Location.x ? a.Location.x.CompareTo(b.Location.x)
                : a.Location.y != b.Location.y ? a.Location.y.CompareTo(b.Location.y)
                : a.From.x != b.From.x ? a.From.x.CompareTo(b.From.x) : a.From.y.CompareTo(b.From.y));
            return all;
        }
    }

    /// <summary>
    /// The walk on from <paramref name="end"/> (a road's or staircase's end, <paramref name="width"/> wide) at
    /// <paramref name="placed"/>: to the nearest of its entrance landings where the line of sight from a player's eye at the end
    /// to one at the landing (<see cref="TerrainBlocks"/>) passes over <paramref name="ground"/> read every <see cref="Step"/>;
    /// else up to its ring (<paramref name="ring"/> from its centre, 0: none) where the end stands outside it;
    /// else none. None where the end is on that landing already (within one step of it). <paramref name="why"/>: for the log.
    /// </summary>
    internal static Corridor? Plan(PlacedLocation placed, Vector2 end, float width, float ring, Func<float, float, float> ground, out string why)
    {
        PlacedLocationShape? target = null;
        foreach (PlacedLocationShape t in placed.EntranceTargets)
            if (target == null || (t.Landing - end).sqrMagnitude < (target.Landing - end).sqrMagnitude) target = t;
        if (target == null) { why = "no landing"; return null; }
        Vector2 landing = target.Landing;
        float length = Vector2.Distance(end, landing);
        if (length <= Step) { why = "on its landing"; return null; }
        int n = Mathf.CeilToInt(length / Step);
        var points = new List<Vector2>(n + 1);
        var heights = new List<float>(n + 1);
        for (int i = 0; i <= n; i++)
        {
            Vector2 p = Vector2.Lerp(end, landing, (float)i / n);
            points.Add(p);
            heights.Add(ground(p.x, p.y));
        }
        if (TerrainBlocks(points, heights) is not Vector2 hill)
        {
            why = "to its entrance landing, in sight over the ground";
            return new Corridor(end, landing, width, placed.Centre, true);
        }
        string blocked = FormattableString.Invariant($"the ground at ({hill.x:F1}, {hill.y:F1}) stands between it and its entrance");
        if (ring <= 0f || Vector2.Distance(end, placed.Centre) <= ring)
        {
            why = $"none: {blocked}, and the end is within its ring";
            return null;
        }
        foreach (Vector2 p in points)
            if (Vector2.Distance(p, placed.Centre) <= ring)
            {
                why = $"to its ring: {blocked}";
                return Vector2.Distance(end, p) <= Step ? null : new Corridor(end, p, width, placed.Centre, false);
            }
        why = $"none: {blocked}, and the walk never meets its ring";
        return null;
    }

    /// <summary>Where the ground first stands over the line of sight between a player's eye
    /// (<see cref="RoadRockPolicy.PlayerHeight"/> over the ground) at the first and the last of <paramref name="points"/>, read at
    /// each point between (<paramref name="heights"/>, the ground there); null where it never does: the ground alone, no rock.</summary>
    internal static Vector2? TerrainBlocks(List<Vector2> points, List<float> heights)
    {
        int n = points.Count - 1;
        if (n < 2) return null;
        return TerrainBlocks(points, heights, heights[0] + RoadRockPolicy.PlayerHeight, heights[n] + RoadRockPolicy.PlayerHeight);
    }

    /// <summary>Where the ground first stands over the line of sight from <paramref name="from"/> over the first of
    /// <paramref name="points"/> to <paramref name="to"/> over the last, read at each point between (<paramref name="heights"/>, the
    /// ground there; a point not read is negative infinity); null where it never does. The one line of sight over the ground
    /// (the walk on's, and a passing road's sight of a Location, RoadNetworkGenerator.SeesAPiece).</summary>
    internal static Vector2? TerrainBlocks(List<Vector2> points, List<float> heights, float from, float to)
    {
        int n = points.Count - 1;
        for (int i = 1; i < n; i++)
            if (heights[i] > Mathf.Lerp(from, to, (float)i / n)) return points[i];
        return null;
    }

    /// <summary>Plans (<see cref="Plan"/>) and records the walk on from a laid end; logs it with the roads log.</summary>
    internal static void Record(PlacedLocation placed, Vector2 end, float width, float ring, string rung, bool log)
    {
        Corridor? c = Plan(placed, end, width, ring, placed.Ground, out string why);
        int tag = CrossIslandReads.Tag;
        if (c is Corridor corridor) lock (s_gate) s_corridors.Add((corridor, CrossIslandReads.IsHidden(tag) ? tag : 0));
        if (log)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant(
                $"[WALKON] {placed.Record.Prefab} at ({placed.Centre.x:F1}, {placed.Centre.y:F1}), {rung} end ({end.x:F1}, {end.y:F1}), {width:F1} m: ") +
                (c is Corridor k ? FormattableString.Invariant($"{k.Length:F1} m to ({k.To.x:F1}, {k.To.y:F1}), {why}") : why));
    }

    /// <summary>Whether any corridor comes within <paramref name="radius"/> of <paramref name="centre"/>: a zone with one in it
    /// needs a look from the rock pass (StructurePlans.AnyStructureNear).</summary>
    internal static bool AnyNear(Vector3 centre, float radius)
    {
        var c = new Vector2(centre.x, centre.z);
        if (ActiveOverlay is { Length: > 0 } ov)
            for (int i = 0; i < ov.Length; i++)
                if (Geometry2D.DistanceToSegment(c, ov[i].From, ov[i].To) <= radius) return true;
        var view = CrossIslandReads.Capture();
        lock (s_gate)
            foreach (var (k, island) in s_corridors)
                if (view.Sees(island) && Geometry2D.DistanceToSegment(c, k.From, k.To) <= radius) return true;
        return false;
    }

    /// <summary>The zones the boxes (<see cref="AddBoxes"/>) of the corridors recorded for hidden island <paramref name="island"/> (0: in the
    /// open), from the <paramref name="since"/>th recorded on, reach, into <paramref name="zones"/>: part of what an append reaches
    /// (RoadSpatialGrid.ZonesChangedSince).</summary>
    internal static void AddZones(HashSet<Vector2s> zones, int island = 0, int since = 0)
    {
        lock (s_gate)
            for (int c = since; c < s_corridors.Count; c++)
            {
                if (s_corridors[c].island != island) continue;
                Corridor k = s_corridors[c].corridor;
                float half = new Vector2(RoadProfile.PaintEdge(k.Width), RockClearances.ClearanceHalfLength).magnitude;
                int n = Mathf.CeilToInt(k.Length / Step);
                for (int i = 0; i <= n; i++)
                {
                    Vector2 p = Vector2.Lerp(k.From, k.To, n == 0 ? 0f : (float)i / n);
                    NetworkCutoff.ZonesOver(p - new Vector2(half, half), p + new Vector2(half, half), zones);
                }
            }
    }

    /// <summary>
    /// The corridors' boxes within <paramref name="radius"/> of <paramref name="centre"/>, as RockClearances.Near makes a road
    /// point's (RockClearances.Box): one every <see cref="Step"/> from the end to its far point, turned along the walk, as wide as
    /// the corridor's paint (RoadProfile.PaintEdge of its width), from the ground the carve reads there (<paramref name="ground"/>);
    /// a reading where that ground is not known yet is skipped and counted in <paramref name="groundMisses"/>.
    /// </summary>
    internal static void AddBoxes(Vector3 centre, float radius, RockClearances.GroundAt ground, List<RockClearance> boxes, ref int groundMisses)
    {
        var c = new Vector2(centre.x, centre.z);
        foreach (Corridor k in All)
        {
            if (Geometry2D.DistanceToSegment(c, k.From, k.To) > radius) continue;
            Vector2 dir = (k.To - k.From).normalized;
            int n = Mathf.CeilToInt(k.Length / Step);
            for (int i = 0; i <= n; i++)
            {
                Vector2 p = Vector2.Lerp(k.From, k.To, (float)i / n);
                if ((p - c).sqrMagnitude > radius * radius) continue;
                if (!ground(new Vector3(p.x, 0f, p.y), out float surface)) { groundMisses++; continue; }
                boxes.Add(RockClearances.Box(p, dir, RoadProfile.PaintEdge(k.Width), surface, RoadRockPolicy.ClearanceHeight,
                    wholeOnly: false, keepsLocationRocks: true, toTheSky: true));
            }
        }
    }

    private const int Format = 1;

    /// <summary>The record a save keeps: format 1, the count, then per corridor its end, its far point, its width, its
    /// Location's centre and whether it reaches an entrance, in <see cref="All"/>'s order.</summary>
    internal static byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            List<Corridor> all = All;
            w.Write(Format);
            w.Write(all.Count);
            foreach (Corridor k in all)
            {
                w.Write(k.From.x); w.Write(k.From.y); w.Write(k.To.x); w.Write(k.To.y);
                w.Write(k.Width); w.Write(k.Location.x); w.Write(k.Location.y); w.Write(k.ToEntrance);
            }
        }
        return ms.ToArray();
    }

    /// <summary>Replaces the corridors with saved ones (<see cref="Serialize"/>); none saved leaves none. A damaged record throws
    /// and changes nothing.</summary>
    internal static void Load(byte[]? data)
    {
        var read = new List<Corridor>();
        if (data != null && data.Length > 0)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            int format = r.ReadInt32();
            if (format != Format) throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture, "walk-on corridors format {0}", format));
            int count = r.ReadInt32();
            if (count < 0 || count > 100000) throw new InvalidDataException($"invalid walk-on corridor count {count}");
            for (int i = 0; i < count; i++)
            {
                var from = new Vector2(r.ReadSingle(), r.ReadSingle());
                var to = new Vector2(r.ReadSingle(), r.ReadSingle());
                float width = r.ReadSingle();
                var location = new Vector2(r.ReadSingle(), r.ReadSingle());
                bool toEntrance = r.ReadBoolean();
                if (!RoadConstants.InWorld(from) || !RoadConstants.InWorld(to) || !(width > 0f) || float.IsInfinity(width))
                    throw new InvalidDataException(FormattableString.Invariant($"invalid walk-on corridor at ({from.x}, {from.y})"));
                read.Add(new Corridor(from, to, width, location, toEntrance));
            }
        }
        lock (s_gate)
        {
            s_corridors.Clear();
            foreach (Corridor k in read) s_corridors.Add((k, 0));
        }
    }
}
