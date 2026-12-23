using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-authoritative persisted state for RoadClutter, strictly separated from structure markers and persistence
/// (docs/OWNERS.md).
/// Tracks decided zones (even when empty), pending/completed groups, clear-area footprints, and supports additive
/// versioned binary persistence (<c>ProceduralRoads_Clutter</c>, magic <c>PRC1</c>).
/// </summary>
public static class RoadClutterState
{
    internal const int FormatVersion = 1;
    private const int Magic = 0x31435250; // "PRC1"
    private const int MaxSavedZones = 500_000;
    private const int MaxSavedGroups = 500_000;
    private const int MaxPiecesPerGroup = 64;
    private const int MaxStringLength = 512;

    /// <summary>Separate ZDO ownership marker for clutter pieces (NEVER sets StructurePlans.MarkerHash == 1).</summary>
    public static readonly int ClutterMarkerHash = "ProceduralRoads_Clutter".GetStableHashCode();

    /// <summary>Stable group ID carried on each spawned clutter piece ZDO.</summary>
    public static readonly int ClutterGroupHash = "ProceduralRoads_ClutterGroup".GetStableHashCode();

    /// <summary>Stable piece key (<c>groupId:pieceId</c>) carried on each spawned clutter piece ZDO for interruption reconciliation.</summary>
    public static readonly int ClutterPieceHash = "ProceduralRoads_ClutterPiece".GetStableHashCode();

    /// <summary>Origin pack GUID carried on each spawned clutter piece ZDO for scoped pack cleanup.</summary>
    public static readonly int ClutterPackHash = "ProceduralRoads_ClutterPack".GetStableHashCode();

    private static readonly object s_gate = new();
    private static readonly HashSet<Vector2s> s_decidedZones = new();
    private static readonly Dictionary<Vector2s, List<ClutterGroupPlan>> s_groupsByZone = new();
    private static readonly Dictionary<string, ClutterGroupPlan> s_groupsById = new(StringComparer.Ordinal);
    private static int s_stateRevision;
    private static volatile bool s_dirty;

    /// <summary>Increments whenever decided zones or clutter groups change.</summary>
    public static int Revision { get { lock (s_gate) return s_stateRevision; } }

    /// <summary>True when in-memory clutter state has unpersisted changes to flush at world save.</summary>
    public static bool Dirty => s_dirty;

    internal static void ClearDirty() => s_dirty = false;

    public static int DecidedZoneCount { get { lock (s_gate) return s_decidedZones.Count; } }

    public static int TotalGroupCount
    {
        get
        {
            lock (s_gate)
            {
                int count = 0;
                foreach (ClutterGroupPlan g in s_groupsById.Values)
                    if (!g.Retired) count++;
                return count;
            }
        }
    }

    public static int TotalPieceCount
    {
        get
        {
            lock (s_gate)
            {
                int count = 0;
                foreach (ClutterGroupPlan g in s_groupsById.Values)
                    if (!g.Retired) count += g.Pieces.Count;
                return count;
            }
        }
    }

    /// <summary>Resets all in-memory clutter state on world unload or fresh reset.</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            bool had = s_decidedZones.Count > 0 || s_groupsById.Count > 0;
            s_decidedZones.Clear();
            s_groupsByZone.Clear();
            s_groupsById.Clear();
            s_dirty = false;
            if (had) s_stateRevision++;
        }
    }

    public static bool IsZoneDecided(Vector2s zone)
    {
        lock (s_gate) return s_decidedZones.Contains(zone);
    }

    /// <summary>Records a zone decision (even when empty) and stores its reserved groups.</summary>
    public static void RecordZoneDecision(Vector2s zone, IReadOnlyList<ClutterGroupPlan> groups)
    {
        lock (s_gate)
        {
            s_decidedZones.Add(zone);
            if (!s_groupsByZone.TryGetValue(zone, out List<ClutterGroupPlan>? list))
                s_groupsByZone[zone] = list = new List<ClutterGroupPlan>();

            for (int i = 0; i < groups.Count; i++)
            {
                ClutterGroupPlan g = groups[i];
                if (s_groupsById.ContainsKey(g.GroupId)) continue;
                list.Add(g);
                s_groupsById[g.GroupId] = g;
            }
            s_dirty = true;
            s_stateRevision++;
        }
    }

    /// <summary>Returns a snapshot of all non-retired groups in <paramref name="zone"/>.</summary>
    public static List<ClutterGroupPlan> GetGroupsInZone(Vector2s zone)
    {
        lock (s_gate)
        {
            if (!s_groupsByZone.TryGetValue(zone, out var list) || list.Count == 0)
                return new List<ClutterGroupPlan>();
            var copy = new List<ClutterGroupPlan>(list.Count);
            for (int i = 0; i < list.Count; i++)
                if (!list[i].Retired) copy.Add(list[i]);
            return copy;
        }
    }

    /// <summary>Returns all non-retired groups in <paramref name="centerZone"/> and its <paramref name="zoneRadius"/> halo (for spacing preservation).</summary>
    public static List<ClutterGroupPlan> GetReservationsNearZone(Vector2s centerZone, int zoneRadius)
    {
        lock (s_gate)
        {
            var result = new List<ClutterGroupPlan>();
            if (s_groupsByZone.Count == 0 || zoneRadius < 0) return result;
            long gridCells = (2L * zoneRadius + 1L) * (2L * zoneRadius + 1L);
            if (gridCells <= s_groupsByZone.Count)
            {
                for (int dz = -zoneRadius; dz <= zoneRadius; dz++)
                    for (int dx = -zoneRadius; dx <= zoneRadius; dx++)
                    {
                        if (!s_groupsByZone.TryGetValue(new Vector2s(centerZone.x + dx, centerZone.y + dz), out var list))
                            continue;
                        for (int i = 0; i < list.Count; i++)
                            if (!list[i].Retired) result.Add(list[i]);
                    }
            }
            else
            {
                foreach (var kv in s_groupsByZone)
                {
                    if (Mathf.Abs(kv.Key.x - centerZone.x) > zoneRadius || Mathf.Abs(kv.Key.y - centerZone.y) > zoneRadius)
                        continue;
                    List<ClutterGroupPlan> list = kv.Value;
                    for (int i = 0; i < list.Count; i++)
                        if (!list[i].Retired) result.Add(list[i]);
                }
            }
            return result;
        }
    }

    /// <summary>Returns a snapshot of all tracked groups (including completed, excluding retired).</summary>
    public static List<ClutterGroupPlan> SnapshotAllGroups()
    {
        lock (s_gate)
        {
            var result = new List<ClutterGroupPlan>(s_groupsById.Count);
            foreach (ClutterGroupPlan g in s_groupsById.Values)
                if (!g.Retired) result.Add(g);
            return result;
        }
    }

    /// <summary>Marks a group completed so reload/repair/destruction never re-spawns or farms it.</summary>
    public static bool MarkGroupCompleted(string groupId)
    {
        lock (s_gate)
        {
            if (!s_groupsById.TryGetValue(groupId, out ClutterGroupPlan? g) || g.Completed)
                return false;
            g.Completed = true;
            s_dirty = true;
            s_stateRevision++;
            return true;
        }
    }

    /// <summary>
    /// Marks non-retired completed groups in <paramref name="zone"/> uncompleted so a zone generated fresh after an
    /// external zone reset (e.g. Upgrade World <c>zones_reset</c>) with no live clutter ZDOs and no player pieces
    /// re-emits its completed clutter groups once (docs/OWNERS.md). Retired groups stay retired.
    /// </summary>
    public static int ResetZoneForRegeneration(Vector2s zone)
    {
        lock (s_gate)
        {
            if (!s_decidedZones.Contains(zone) || !s_groupsByZone.TryGetValue(zone, out var list) || list.Count == 0)
                return 0;
            int reset = 0;
            for (int i = 0; i < list.Count; i++)
            {
                ClutterGroupPlan g = list[i];
                if (g.Retired || !g.Completed) continue;
                g.Completed = false;
                reset++;
            }
            if (reset > 0)
            {
                s_dirty = true;
                s_stateRevision++;
            }
            return reset;
        }
    }

    /// <summary>Returns true when <paramref name="groupId"/> refers to an active (non-retired) clutter group.</summary>
    public static bool HasActiveGroup(string groupId)
    {
        if (string.IsNullOrEmpty(groupId)) return false;
        lock (s_gate)
            return s_groupsById.TryGetValue(groupId, out ClutterGroupPlan? g) && !g.Retired;
    }

    /// <summary>
    /// Targeted zone invalidation for <see cref="RoadNetworkCommitLog.TryRevertCommit"/>: removes tracked clutter groups
    /// in <paramref name="removedGroupIds"/> from <paramref name="zone"/> (eliminating stale clear areas and preventing
    /// orphaned re-emission), preserves any surviving valid clutter groups on remaining roads in <paramref name="zone"/>,
    /// and un-decides <paramref name="zone"/> when no surviving non-retired groups remain so future roads/regenerations
    /// plan cleanly (docs/OWNERS.md).
    /// </summary>
    public static int InvalidateRevertedZone(Vector2s zone, IReadOnlyCollection<string> removedGroupIds)
    {
        lock (s_gate)
        {
            int removed = 0;
            bool changed = false;
            int remainingActive = 0;

            if (s_groupsByZone.TryGetValue(zone, out List<ClutterGroupPlan>? list))
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    ClutterGroupPlan g = list[i];
                    bool shouldRemove = false;
                    if (removedGroupIds != null && removedGroupIds.Count > 0)
                    {
                        foreach (string id in removedGroupIds)
                        {
                            if (string.Equals(g.GroupId, id, StringComparison.Ordinal))
                            {
                                shouldRemove = true;
                                break;
                            }
                        }
                    }
                    if (shouldRemove)
                    {
                        list.RemoveAt(i);
                        s_groupsById.Remove(g.GroupId);
                        removed++;
                        changed = true;
                    }
                    else if (!g.Retired)
                    {
                        remainingActive++;
                    }
                }

                if (remainingActive == 0)
                {
                    // Drop any leftover retired entries for this zone and un-decide it cleanly.
                    for (int i = 0; i < list.Count; i++)
                        s_groupsById.Remove(list[i].GroupId);
                    s_groupsByZone.Remove(zone);
                    if (s_decidedZones.Remove(zone))
                        changed = true;
                }
            }
            else if (s_decidedZones.Remove(zone))
            {
                changed = true;
            }

            if (changed)
            {
                s_dirty = true;
                s_stateRevision++;
            }
            return removed;
        }
    }

    /// <summary>Retires a group (e.g. failed/unsafe completion, pack cleanup, or closed BridgeJob).</summary>
    public static bool RetireGroup(string groupId)
    {
        lock (s_gate)
        {
            if (!s_groupsById.TryGetValue(groupId, out ClutterGroupPlan? g) || g.Retired)
                return false;
            g.Retired = true;
            g.Completed = true;
            s_dirty = true;
            s_stateRevision++;
            return true;
        }
    }

    /// <summary>
    /// Read-only vegetation clear-area lookup for <paramref name="zone"/> (docs/OWNERS.md).
    /// Returns the exact footprints of reserved or committed clutter groups; NEVER plans new groups!
    /// </summary>
    public static List<(Vector3 centre, float radius)> GetClearAreas(Vector2s zone)
    {
        var areas = new List<(Vector3 centre, float radius)>();
        lock (s_gate)
        {
            if (!s_groupsByZone.TryGetValue(zone, out var list) || list.Count == 0)
                return areas;
            for (int i = 0; i < list.Count; i++)
            {
                ClutterGroupPlan g = list[i];
                if (g.Retired) continue;
                areas.Add((g.Anchor, Mathf.Max(0.5f, g.FootprintRadius)));
            }
        }
        return areas;
    }

    /// <summary>Serializes clutter state into a compact versioned binary record (<c>PRC1</c>; docs/OWNERS.md).</summary>
    public static byte[] Serialize()
    {
        List<Vector2s> zones;
        List<ClutterGroupPlan> groups;
        lock (s_gate)
        {
            zones = new List<Vector2s>(s_decidedZones);
            groups = new List<ClutterGroupPlan>(s_groupsById.Values);
        }
        zones.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        groups.Sort((a, b) => string.CompareOrdinal(a.GroupId, b.GroupId));

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(zones.Count);
            for (int i = 0; i < zones.Count; i++)
            {
                w.Write((int)zones[i].x);
                w.Write((int)zones[i].y);
            }

            w.Write(groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                ClutterGroupPlan g = groups[i];
                w.Write(g.GroupId);
                w.Write(g.PackGuid);
                w.Write(g.RuleId);
                w.Write((byte)g.Category);
                w.Write((byte)g.SlotType);
                w.Write((byte)g.Priority);
                w.Write(g.SlotHash);
                w.Write((int)g.OwnerZone.x);
                w.Write((int)g.OwnerZone.y);
                w.Write(g.Anchor.x);
                w.Write(g.Anchor.y);
                w.Write(g.Anchor.z);
                w.Write(g.FootprintRadius);
                w.Write(g.SameSpacing);
                w.Write(g.CategorySpacing);
                w.Write(g.AnySpacing);
                w.Write(g.BridgeJobId);
                w.Write(g.Completed);
                w.Write(g.Retired);

                // Keep full pieces while pending so interrupted spawns can finish cleanly; completed groups still retain pieces for reconciliation/diagnostics.
                w.Write(g.Pieces.Count);
                for (int p = 0; p < g.Pieces.Count; p++)
                {
                    ClutterPiecePlan piece = g.Pieces[p];
                    w.Write(piece.PieceKey);
                    w.Write(piece.PieceId);
                    w.Write(piece.Prefab);
                    w.Write((byte)piece.Role);
                    w.Write(piece.Position.x);
                    w.Write(piece.Position.y);
                    w.Write(piece.Position.z);
                    w.Write(piece.YawDegrees);
                    w.Write(piece.PitchDegrees);
                    w.Write(piece.RollDegrees);
                    w.Write(piece.HealthFraction);
                    w.Write(piece.InitialFuel);
                    w.Write(piece.SignText);
                    w.Write(piece.Radius);
                }
            }
        }
        return ms.ToArray();
    }

    /// <summary>Loads clutter state from a persisted binary record (<see cref="Serialize"/>). Null/empty resets cleanly.</summary>
    public static void Load(byte[]? data)
    {
        if (data == null || data.Length == 0)
        {
            Reset();
            return;
        }

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8);

        int magic = r.ReadInt32();
        if (magic != Magic) throw new InvalidDataException($"unknown clutter record magic 0x{magic:X8}");
        int version = r.ReadInt32();
        if (version != FormatVersion) throw new InvalidDataException($"unsupported clutter record format {version}");

        int zoneCount = r.ReadInt32();
        if (zoneCount < 0 || zoneCount > MaxSavedZones) throw new InvalidDataException($"invalid clutter zone count {zoneCount}");
        var zones = new List<Vector2s>(zoneCount);
        for (int i = 0; i < zoneCount; i++)
            zones.Add(new Vector2s(r.ReadInt32(), r.ReadInt32()));

        int groupCount = r.ReadInt32();
        if (groupCount < 0 || groupCount > MaxSavedGroups) throw new InvalidDataException($"invalid clutter group count {groupCount}");
        var groups = new List<ClutterGroupPlan>(groupCount);
        for (int i = 0; i < groupCount; i++)
        {
            string groupId = ReadBoundedString(r, "GroupId");
            string packGuid = ReadBoundedString(r, "PackGuid");
            string ruleId = ReadBoundedString(r, "RuleId");
            var category = (ClutterCategory)r.ReadByte();
            if (!Enum.IsDefined(typeof(ClutterCategory), category))
                throw new InvalidDataException($"invalid clutter category {(int)category}");
            var slotType = (ClutterSlotType)r.ReadByte();
            if (!Enum.IsDefined(typeof(ClutterSlotType), slotType))
                throw new InvalidDataException($"invalid clutter slot type {(int)slotType}");
            var priority = (ClutterPriority)r.ReadByte();
            if (!Enum.IsDefined(typeof(ClutterPriority), priority))
                throw new InvalidDataException($"invalid clutter priority {(int)priority}");
            ulong slotHash = r.ReadUInt64();
            var ownerZone = new Vector2s(r.ReadInt32(), r.ReadInt32());
            var anchor = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float footprint = r.ReadSingle();
            float sameSp = r.ReadSingle();
            float catSp = r.ReadSingle();
            float anySp = r.ReadSingle();
            string bridgeJobId = ReadBoundedString(r, "BridgeJobId");
            bool completed = r.ReadBoolean();
            bool retired = r.ReadBoolean();

            int pieceCount = r.ReadInt32();
            if (pieceCount < 0 || pieceCount > MaxPiecesPerGroup)
                throw new InvalidDataException($"invalid clutter piece count {pieceCount}");
            var pieces = new List<ClutterPiecePlan>(pieceCount);
            for (int p = 0; p < pieceCount; p++)
            {
                string pieceKey = ReadBoundedString(r, "PieceKey");
                string pieceId = ReadBoundedString(r, "PieceId");
                string prefab = ReadBoundedString(r, "Prefab");
                var role = (ClutterPieceRole)r.ReadByte();
                if (!Enum.IsDefined(typeof(ClutterPieceRole), role))
                    throw new InvalidDataException($"invalid clutter piece role {(int)role}");
                var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float yaw = r.ReadSingle();
                float pitch = r.ReadSingle();
                float roll = r.ReadSingle();
                float hp = r.ReadSingle();
                float fuel = r.ReadSingle();
                string signText = ReadBoundedString(r, "SignText");
                float radius = r.ReadSingle();
                pieces.Add(new ClutterPiecePlan(pieceKey, pieceId, prefab, role, pos, yaw, pitch, roll, hp, fuel, signText, radius));
            }
            groups.Add(new ClutterGroupPlan(
                groupId, packGuid, ruleId, category, slotType, priority, slotHash, ownerZone,
                anchor, footprint, sameSp, catSp, anySp, bridgeJobId, pieces, completed, retired));
        }

        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new InvalidDataException("trailing bytes in clutter record");

        lock (s_gate)
        {
            s_decidedZones.Clear();
            s_groupsByZone.Clear();
            s_groupsById.Clear();
            for (int i = 0; i < zones.Count; i++) s_decidedZones.Add(zones[i]);
            for (int i = 0; i < groups.Count; i++)
            {
                ClutterGroupPlan g = groups[i];
                s_groupsById[g.GroupId] = g;
                if (!s_groupsByZone.TryGetValue(g.OwnerZone, out var list))
                    s_groupsByZone[g.OwnerZone] = list = new List<ClutterGroupPlan>();
                list.Add(g);
            }
            s_dirty = false;
            s_stateRevision++;
        }
    }

    private static string ReadBoundedString(BinaryReader r, string field)
    {
        string s = r.ReadString();
        if (s.Length > MaxStringLength)
            throw new InvalidDataException($"clutter field '{field}' exceeds length limit");
        return s;
    }
}
