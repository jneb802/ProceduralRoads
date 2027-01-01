using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-authoritative persisted state for RoadClutter, strictly separated from structure markers and persistence
/// (docs/OWNERS.md).
/// Tracks decided zones (even when empty), pending/completed groups and clear-area footprints, saved on the server only
/// as one binary record (<c>ProceduralRoads_Clutter</c>, magic <c>PRC1</c>, format <see cref="FormatVersion"/>).
/// </summary>
public static partial class RoadClutterState
{
    internal const int FormatVersion = 2;
    private const int Magic = 0x31435250; // "PRC1"
    private const int MaxPiecesPerGroup = 96;
    private const int MaxStringLength = 512;

    /// <summary>The fewest bytes a saved zone, group and piece take (their fixed fields, each string empty: one length
    /// byte): a count in a record is refused where the bytes left cannot hold that many.</summary>
    private const int ZoneBytes = 2 * sizeof(int);
    private const int GroupBytes = 4 * sizeof(byte) + 3 * sizeof(byte) + sizeof(ulong) + ZoneBytes + 7 * sizeof(float)
        + 2 * sizeof(bool) + sizeof(byte) + 2 * sizeof(int);
    private const int PieceBytes = 4 * sizeof(byte) + sizeof(byte) + 9 * sizeof(float) + sizeof(bool);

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
    private static volatile int s_zoneWithGroupsCount;

    /// <summary>Fast lock-free check whether any zone currently holds tracked clutter groups.</summary>
    public static bool HasAnyGroups => s_zoneWithGroupsCount > 0;

    /// <summary>Increments whenever decided zones or clutter groups change.</summary>
    public static int Revision { get { lock (s_gate) return s_stateRevision; } }

    /// <summary>True when in-memory clutter state has unpersisted changes to flush at world save.</summary>
    public static bool Dirty => s_dirty;

    /// <summary>Counts active (non-retired) groups across the world keyed by <c>PackGuid:RuleId</c>.</summary>
    public static Dictionary<string, int> CountActiveGroupsByRule()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        lock (s_gate)
        {
            foreach (ClutterGroupPlan g in s_groupsById.Values)
            {
                if (g.Retired) continue;
                string key = $"{g.PackGuid}:{g.RuleId}";
                counts[key] = counts.TryGetValue(key, out int prev) ? prev + 1 : 1;
            }
        }
        return counts;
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
            s_zoneWithGroupsCount = 0;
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
            for (int i = 0; i < groups.Count; i++)
                Add(groups[i]);
            s_zoneWithGroupsCount = s_groupsByZone.Count;
            s_dirty = true;
            s_stateRevision++;
        }
    }

    /// <summary>Tracks <paramref name="g"/> under the zone that owns it, for a decision and a load alike; a group already
    /// tracked is left as it is. The caller holds <see cref="s_gate"/>.</summary>
    private static void Add(ClutterGroupPlan g)
    {
        if (s_groupsById.ContainsKey(g.GroupId)) return;
        if (!s_groupsByZone.TryGetValue(g.OwnerZone, out List<ClutterGroupPlan>? list))
            s_groupsByZone[g.OwnerZone] = list = new List<ClutterGroupPlan>();
        list.Add(g);
        s_groupsById[g.GroupId] = g;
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

    /// <summary>
    /// Read-only dirt-patch disc lookup for <paramref name="zone"/> and its 1-zone border halo so
    /// <see cref="RoadTerrainModifier"/> can paint soft grass-clearing dirt under camps, benches, gardens, and shelters
    /// in the normal terrain pass (zero post-spawn <c>Heightmap.Regenerate()</c> hitches, zero height edits).
    /// Covers both the group centroid (<see cref="ClutterPlacementSpec.DirtPatchRadius"/>) and each individual ground
    /// piece (<c>piece.Radius + 0.65 m</c>) so tall grass never pokes through offset wood stacks or log benches.
    /// </summary>
    public static List<(Vector2 center, float radius)> GetDirtPatchesNearZone(Vector2s zone)
    {
        var patches = new List<(Vector2 center, float radius)>();
        lock (s_gate)
        {
            if (s_groupsByZone.Count == 0) return patches;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!s_groupsByZone.TryGetValue(new Vector2s(zone.x + dx, zone.y + dz), out var list) || list.Count == 0)
                        continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        ClutterGroupPlan g = list[i];
                        if (g.Retired || g.Pieces.Count == 0) continue;
                        if (!RoadClutterCatalog.TryGetRule(g.RuleId, out ClutterRuleSpec? rule)
                            || rule == null || rule.Placement.DirtPatchRadius <= 0.1f)
                            continue;

                        float sumX = 0f, sumZ = 0f;
                        int groundCount = 0;
                        for (int p = 0; p < g.Pieces.Count; p++)
                        {
                            ClutterPiecePlan piece = g.Pieces[p];
                            if (piece.Role == ClutterPieceRole.OverheadSpan) continue;
                            sumX += piece.Position.x;
                            sumZ += piece.Position.z;
                            groundCount++;
                            patches.Add((new Vector2(piece.Position.x, piece.Position.z), Mathf.Max(1.10f, piece.Radius + 0.65f)));
                        }
                        if (groundCount > 0)
                            patches.Add((new Vector2(sumX / groundCount, sumZ / groundCount), rule.Placement.DirtPatchRadius));
                    }
                }
        }
        return patches;
    }

    /// <summary>The clutter state as the save writes it (<c>PRC1</c>; docs/OWNERS.md), read under the lock that clears
    /// <see cref="Dirty"/>: a change made while it is written stays owed to the next save.</summary>
    public static byte[] Serialize()
    {
        List<Vector2s> zones;
        List<ClutterGroupPlan> groups;
        lock (s_gate)
        {
            zones = new List<Vector2s>(s_decidedZones);
            groups = new List<ClutterGroupPlan>(s_groupsById.Values);
            s_dirty = false;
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
                w.Write((byte)g.Rarity);
                w.Write(g.MaxPerWorld);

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
                    w.Write(piece.TerrainSeated);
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
        if (version != FormatVersion)
            throw new InvalidDataException($"unsupported clutter record format {version}");

        int zoneCount = ReadCount(r, ZoneBytes, "zone");
        var zones = new List<Vector2s>(zoneCount);
        for (int i = 0; i < zoneCount; i++)
            zones.Add(ReadZone(r));

        int groupCount = ReadCount(r, GroupBytes, "group");
        var groups = new List<ClutterGroupPlan>(groupCount);
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < groupCount; i++)
        {
            string groupId = ReadBoundedString(r, "GroupId");
            if (!groupIds.Add(groupId)) throw new InvalidDataException($"duplicate clutter group '{groupId}'");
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
            Vector2s ownerZone = ReadZone(r);
            var anchor = new Vector3(ReadFinite(r, "Anchor.x"), ReadFinite(r, "Anchor.y"), ReadFinite(r, "Anchor.z"));
            float footprint = ReadFinite(r, "FootprintRadius");
            float sameSp = ReadFinite(r, "SameSpacing");
            float catSp = ReadFinite(r, "CategorySpacing");
            float anySp = ReadFinite(r, "AnySpacing");
            string bridgeJobId = ReadBoundedString(r, "BridgeJobId");
            bool completed = r.ReadBoolean();
            bool retired = r.ReadBoolean();

            var rarity = (ClutterRarity)r.ReadByte();
            if (!Enum.IsDefined(typeof(ClutterRarity), rarity))
                throw new InvalidDataException($"invalid clutter rarity {(int)rarity}");
            int maxPerWorld = r.ReadInt32();
            if (maxPerWorld < 0)
                throw new InvalidDataException($"invalid clutter MaxPerWorld {maxPerWorld}");

            int pieceCount = ReadCount(r, PieceBytes, "piece");
            if (pieceCount > MaxPiecesPerGroup)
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
                var pos = new Vector3(ReadFinite(r, "Piece.x"), ReadFinite(r, "Piece.y"), ReadFinite(r, "Piece.z"));
                float yaw = ReadFinite(r, "Piece.yaw");
                float pitch = ReadFinite(r, "Piece.pitch");
                float roll = ReadFinite(r, "Piece.roll");
                float hp = ReadFinite(r, "Piece.hp");
                float fuel = ReadFinite(r, "Piece.fuel");
                string signText = ReadBoundedString(r, "SignText");
                float radius = ReadFinite(r, "Piece.radius");
                bool terrainSeated = r.ReadBoolean();
                pieces.Add(new ClutterPiecePlan(pieceKey, pieceId, prefab, role, pos, yaw, pitch, roll, hp, fuel, signText, radius, terrainSeated));
            }
            groups.Add(new ClutterGroupPlan(
                groupId, packGuid, ruleId, category, slotType, priority, slotHash, ownerZone,
                anchor, footprint, sameSp, catSp, anySp, bridgeJobId, pieces, completed, retired, rarity, maxPerWorld));
        }

        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new InvalidDataException("trailing bytes in clutter record");

        lock (s_gate)
        {
            s_decidedZones.Clear();
            s_groupsByZone.Clear();
            s_groupsById.Clear();
            for (int i = 0; i < zones.Count; i++) s_decidedZones.Add(zones[i]);
            for (int i = 0; i < groups.Count; i++) Add(groups[i]);
            s_zoneWithGroupsCount = s_groupsByZone.Count;
            s_dirty = false;
            s_stateRevision++;
        }
    }

    /// <summary>A count of entries each at least <paramref name="entryBytes"/> long: refused when negative or more than the
    /// bytes left can hold.</summary>
    private static int ReadCount(BinaryReader r, int entryBytes, string what)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > (r.BaseStream.Length - r.BaseStream.Position) / entryBytes)
            throw new InvalidDataException($"invalid clutter {what} count {count}");
        return count;
    }

    private static string ReadBoundedString(BinaryReader r, string field)
    {
        string s = r.ReadString();
        if (s.Length > MaxStringLength)
            throw new InvalidDataException($"clutter field '{field}' exceeds length limit");
        return s;
    }

    private static float ReadFinite(BinaryReader r, string field)
    {
        float v = r.ReadSingle();
        if (!ManualRoadDraft.IsFinite(v))
            throw new InvalidDataException($"non-finite clutter field '{field}'");
        return v;
    }

    private static Vector2s ReadZone(BinaryReader r)
    {
        int x = r.ReadInt32();
        int y = r.ReadInt32();
        if (x < short.MinValue || x > short.MaxValue || y < short.MinValue || y > short.MaxValue)
            throw new InvalidDataException($"clutter zone coordinate out of range ({x}, {y})");
        return new Vector2s(x, y);
    }
}
