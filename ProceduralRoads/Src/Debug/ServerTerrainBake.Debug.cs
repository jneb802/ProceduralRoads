using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProceduralRoads;

public static partial class ServerTerrainBake
{
    private const float ProbeEverySeconds = 5f;

    private static bool? s_probe;

    private static bool Probe => s_probe ??= DebugSwitches.Flag("PEER_PROBE", false);

    private static float s_nextProbe;

    /// <summary>
    /// PROCEDURALROADS_PEER_PROBE: where each connected player stands, against
    /// the generated ground and the nearest road point. A player's height
    /// comes from their own client's physics, so a player standing on a
    /// raised road that their client did not build would show it here.
    /// Peers are numbered, never named.
    /// </summary>
    static partial void ProbePeers()
    {
        if (!Probe) return;
        float now = Time.time;
        if (now < s_nextProbe)
            return;
        s_nextProbe = now + ProbeEverySeconds;

        List<ZNetPeer> peers = ZNet.instance.GetPeers();
        for (int i = 0; i < peers.Count; i++)
        {
            ZNetPeer peer = peers[i];
            ZDO? character = peer.m_characterID.IsNone() ? null : ZDOMan.instance.GetZDO(peer.m_characterID);
            Vector3 pos = character != null ? character.GetPosition() : peer.m_refPos;
            Vector2s zone = ZoneSystem.GetZone(pos);
            float ground = WorldGenerator.instance != null
                ? NaturalGround.ForDiagnostics(pos.x, pos.z, WorldGenerator.instance)
                : float.NaN;

            string road = "no road point within 3 m";
            if (RoadLifecycleManager.HasNetwork)
            {
                float best = 9f;
                RoadSpatialGrid.RoadPoint? nearest = null;
                var here = new Vector2(pos.x, pos.z);
                foreach (RoadSpatialGrid.RoadPoint rp in RoadSpatialGrid.GetRoadPointsInZone(zone))
                {
                    float d2 = (rp.p - here).sqrMagnitude;
                    if (d2 < best)
                    {
                        best = d2;
                        nearest = rp;
                    }
                }
                if (nearest.HasValue)
                    road = $"road h {nearest.Value.h:F2} at {Mathf.Sqrt(best):F1} m, " +
                           $"player - road {pos.y - nearest.Value.h:+0.00;-0.00}";
            }

            Log.LogInfo($"[PROBE] peer {i + 1} {(character != null ? "player" : "ref")} " +
                        $"({pos.x:F1}, {pos.y:F2}, {pos.z:F1}) zone {zone}: generated ground {ground:F2}, " +
                        $"player - ground {pos.y - ground:+0.00;-0.00}; {road}; {DescribeCompilers(zone)}");
        }
    }

    private static int CountVegetation(Vector2s zone, OwedClearing owed, out int turned)
    {
        int removes = 0, turns = 0;
        if (owed.Areas.AnyRoadOrStructure || owed.Road.Count > 0)
            JudgeVegetation(zone, owed.Areas, owed.Road, (_, verdict, _, _) =>
            {
                if (verdict == VegetationClearing.Lying.Remove) removes++;
                else if (verdict == VegetationClearing.Lying.Turned || verdict == VegetationClearing.Lying.Through) turns++;
            });
        turned = turns;
        return removes;
    }

    /// <summary>road_bake zone and road_bake vegetation: what the pass would remove and turn in the zone now, from the
    /// clearing it owes (<see cref="AssessClearing"/>: none when it owes none) through the pass's own judgement
    /// (<see cref="JudgeVegetation"/>), without touching anything. Saved rocks are not assessed: the rock pass needs the
    /// zone's terrain made.</summary>
    internal static int CountVegetationOnRoad(Vector2s zone) => CountVegetationOnRoad(zone, out _);

    internal static int CountVegetationOnRoad(Vector2s zone, out int turned)
    {
        turned = 0;
        ServerBakePlanner.Clearing clearing = AssessClearing(zone, ZoneSystem.instance.IsZoneGenerated(zone),
            ZoneSystem.instance.m_zones.ContainsKey(zone), out OwedClearing? owed, waitForPlayer: !s_appendClearImmediate.Contains(zone));
        return owed != null && (clearing == ServerBakePlanner.Clearing.Owed || clearing == ServerBakePlanner.Clearing.WaitingForPlayer)
            ? CountVegetation(zone, owed, out turned) : 0;
    }

    /// <summary>road_bake zone's clearing: the pass's own assessment (<see cref="AssessClearing"/>), formatted.</summary>
    private static string DescribeClearing(Vector2s zone, bool generated, bool loadedHere)
    {
        ServerBakePlanner.Clearing clearing = AssessClearing(zone, generated, loadedHere, out OwedClearing? owed, waitForPlayer: !s_appendClearImmediate.Contains(zone));
        switch (clearing)
        {
            case ServerBakePlanner.Clearing.Stopped: return "stopped after a zone exception";
            case ServerBakePlanner.Clearing.Protected: return "protected (the network leaves it as it is), nothing owed";
            case ServerBakePlanner.Clearing.NotGenerated: return "not generated (its generation clears it)";
            case ServerBakePlanner.Clearing.Completed: return "done for the current roads";
        }
        if (owed == null) return "owed";
        string what = owed.Since >= 0 ? $"owed for the roads of appends after {owed.Since}" : "owed for every road";
        int removes = CountVegetation(zone, owed, out int turns);
        return what + (clearing == ServerBakePlanner.Clearing.WaitingForPlayer ? ", waiting for players near it to leave" : "") +
               $": {removes} objects to remove, {turns} to turn" + (owed.Rocks ? ", saved rocks assessed only when the pass runs" : "");
    }

    private static string DescribeCompilers(Vector2s zone)
    {
        List<ZDO> saved = RoadTerrainModifier.SavedTerrainCompilers(zone);
        if (saved.Count == 0)
            return "no terrain compiler";
        if (saved.Count > 1)
            return $"{saved.Count} terrain compilers";
        int stamp = saved[0].GetInt(RoadTerrainModifier.AppliedVersionHash);
        return RoadTerrainModifier.CarriesCurrentRoads(zone, stamp)
            ? "its compiler carries the roads"
            : $"compiler stamped {stamp}";
    }

    /// <summary>road_bake server: the server's own zone machinery, as the running game reports it.</summary>
    public static List<string> DescribeServer()
    {
        var lines = new List<string>();
        if (ZNet.instance == null || ZoneSystem.instance == null)
        {
            lines.Add("No world loaded");
            return lines;
        }
        lines.Add($"server {ZNet.instance.IsServer()}, connection status {ZNet.GetConnectionStatus()} " +
                  "(ZoneSystem.Update returns at once unless this is Connected)");
        lines.Add($"locations generated {ZoneSystem.instance.LocationsGenerated} " +
                  "(on a server Update returns BEFORE CreateLocalZones while this is false)");
        Vector3 rp = ZNet.instance.GetReferencePosition();
        lines.Add($"reference position {rp.x:F1},{rp.y:F1},{rp.z:F1} -> zone {ZoneSystem.GetZone(rp)} " +
                  "(CreateLocalZones sweeps outwards from here)");
        lines.Add($"zones live on the server: {ZoneSystem.instance.m_zones.Count}");
        // Aggregate over the WHOLE collection, separately from the capped
        // listing below. Whether ANY live zone carries road points is the only
        // thing that decides whether WriteLiveCompiler can run at all --
        // ProcessTerrain returns where RoadTerrainModifier.OwesWrite says no before
        // the planner is consulted -- and a capped listing cannot carry that
        // claim, so the count is made over every live zone here.
        int roadBearing = 0;
        int minX = 0, maxX = 0, minY = 0, maxY = 0;
        bool first = true;
        foreach (var kv in ZoneSystem.instance.m_zones)
        {
            if (RoadTerrainModifier.OwesWrite(kv.Key, RoadSpatialGrid.GetRoadPointsInZone(kv.Key)))
                roadBearing++;
            int zx = kv.Key.x;
            int zy = kv.Key.y;
            if (first)
            {
                minX = maxX = zx;
                minY = maxY = zy;
                first = false;
            }
            else
            {
                if (zx < minX) minX = zx;
                if (zx > maxX) maxX = zx;
                if (zy < minY) minY = zy;
                if (zy > maxY) maxY = zy;
            }
        }
        lines.Add($"live zones owed a terrain write (road points or laid walks): {roadBearing} of {ZoneSystem.instance.m_zones.Count} " +
                  "(counted over the WHOLE collection, not the sample below)");
        if (!first)
            lines.Add($"live zone index bounds: x {minX}..{maxX}, y {minY}..{maxY} (whole collection)");
        int shown = 0;
        foreach (var kv in ZoneSystem.instance.m_zones)
        {
            if (shown++ >= 10)
            {
                lines.Add("  ... (first 10 shown)");
                break;
            }
            lines.Add($"  live zone {kv.Key}: {RoadSpatialGrid.GetRoadPointsInZone(kv.Key).Count} road points, " +
                      $"generated {ZoneSystem.instance.IsZoneGenerated(kv.Key)}");
        }
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            Vector3 p = peer.GetRefPos();
            lines.Add($"peer {peer.m_uid} at {p.x:F1},{p.y:F1},{p.z:F1} -> zone {ZoneSystem.GetZone(p)} " +
                      "(peers drive CreateGhostZones, NOT CreateLocalZones)");
        }
        return lines;
    }

    /// <summary>
    /// road_bake zone: what the server knows about one zone and what it would
    /// do about it now. Answers from the save, so it works for zones nobody
    /// has loaded.
    /// </summary>
    public static string DescribeZone(Vector3 point)
    {
        if (ZoneSystem.instance == null || ZDOMan.instance == null)
            return "No world loaded";
        Vector2s zone = ZoneSystem.GetZone(point);
        bool generated = ZoneSystem.instance.IsZoneGenerated(zone);
        bool loadedHere = ZoneSystem.instance.m_zones.ContainsKey(zone);
        List<RoadSpatialGrid.RoadPoint> roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zone);
        int points = roadPoints.Count;
        // The road point nearest the zone centre, as somewhere to stand.
        string sample = "";
        Vector3 centre = ZoneSystem.GetZonePos(zone);
        float best = float.MaxValue;
        foreach (RoadSpatialGrid.RoadPoint rp in roadPoints)
        {
            float d2 = (rp.p - new Vector2(centre.x, centre.z)).sqrMagnitude;
            if (d2 < best)
            {
                best = d2;
                sample = $" (nearest the centre: {rp.p.x:F1} {rp.p.y:F1} at h {rp.h:F2}, {rp.w:F0} m wide{(rp.paintOnly ? ", paint only" : "")})";
            }
        }
        int pieces = StructurePlans.PlannedPieceCount(zone);
        List<ZDO> saved = RoadTerrainModifier.SavedTerrainCompilers(zone);
        List<ServerBakePlanner.Compiler> facts = Describe(saved, zone);
        var described = new List<string>();
        long me = ZDOMan.GetSessionID();
        foreach (ServerBakePlanner.Compiler c in facts)
        {
            string owner = c.Owner == 0 ? "nobody" : c.Owner == me ? "this peer" : c.OwnerActiveHere ? "a peer in the zone" : "a peer elsewhere";
            string current = c.Current ? " (current)" : "";
            described.Add($"stamp {c.AppliedVersion}{current}, owned by {owner}");
        }
        bool walks = points == 0 && RoadTerrainModifier.OwesWrite(zone, roadPoints);
        string next = !RoadTerrainModifier.OwesWrite(zone, roadPoints)
            ? "nothing to write (no road terrain)"
            : ServerBakePlanner.Decide(RoadSpatialGrid.RoadNetworkVersion, generated, NetworkCutoff.Excludes(zone), loadedHere, facts, me).ToString();
        if (s_faults.IsQuarantined(zone))
            next = "stopped after a zone exception; fix the cause, then road_bake again";
        else if (s_faults.IsPaused)
            next = "queue paused after an error; fix the cause, then road_bake again";
        return $"Zone {zone}: generated {generated}, loaded here {loadedHere}, {points} road points{sample}{(walks ? " (written for the laid walks over it alone)" : "")}, " +
               $"{pieces} bridge pieces planned{(StructurePlans.IsSpawned(zone) ? " (spawned)" : "")}; " +
               $"clearing: {DescribeClearing(zone, generated, loadedHere)}; " +
               $"{saved.Count} terrain compiler(s){(described.Count > 0 ? ": " + string.Join("; ", described) : "")}; " +
               $"next: {next}";
    }

    /// <summary>
    /// road_bake find: the road zones nobody has generated yet nearest a
    /// point, each with a road point to stand on (DescribeZone).
    /// </summary>
    public static List<string> FindUngenerated(Vector3 point, float radius, int max)
    {
        var lines = new List<string>();
        if (ZoneSystem.instance == null || !RoadLifecycleManager.HasNetwork)
        {
            lines.Add("No road network");
            return lines;
        }
        var found = new List<KeyValuePair<float, Vector2s>>();
        foreach (Vector2s zone in RoadSpatialGrid.GetZonesWithRoadPoints())
        {
            Vector3 centre = ZoneSystem.GetZonePos(zone);
            float distance = new Vector2(centre.x - point.x, centre.z - point.z).magnitude;
            if (distance <= radius && !ZoneSystem.instance.IsZoneGenerated(zone))
                found.Add(new KeyValuePair<float, Vector2s>(distance, zone));
        }
        found.Sort((a, b) => a.Key.CompareTo(b.Key));
        lines.Add($"{found.Count} ungenerated road zones within {radius:F0} m of ({point.x:F0}, {point.z:F0})");
        for (int i = 0; i < found.Count && i < max; i++)
            lines.Add($"  {found[i].Key:F0} m: {DescribeZone(ZoneSystem.GetZonePos(found[i].Value))}");
        return lines;
    }

    /// <summary>
    /// road_bake vegetation: the generated road zones that still hold the
    /// game's vegetation inside their road's clear areas, most first, each with
    /// a road point to stand on -- what the next clearing pass would take.
    /// </summary>
    public static List<string> FindVegetationOnRoads(int max)
    {
        var lines = new List<string>();
        if (ZoneSystem.instance == null || ZDOMan.instance == null || !RoadLifecycleManager.HasNetwork)
        {
            lines.Add("No road network");
            return lines;
        }
        HashSet<Vector2s> zones = ServerBakePlanner.NetworkZones(out _);
        var found = new List<KeyValuePair<int, Vector2s>>();
        int total = 0;
        foreach (Vector2s zone in zones)
        {
            // A zone that owes nothing (protected, not generated, done) counts none (AssessClearing).
            int count = CountVegetationOnRoad(zone);
            if (count == 0)
                continue;
            found.Add(new KeyValuePair<int, Vector2s>(count, zone));
            total += count;
        }
        found.Sort((a, b) => b.Key.CompareTo(a.Key));
        lines.Add($"{found.Count} road zones owe their clearing {total} objects to remove now (what the bake's pass would take)");
        for (int i = 0; i < found.Count && i < max; i++)
            lines.Add($"  {found[i].Key}: {DescribeZone(ZoneSystem.GetZonePos(found[i].Value))}");
        return lines;
    }

    /// <summary>Go over every road zone of the current network again, from the next frame (road_bake again).</summary>
    public static void Requeue()
    {
        s_faults.Clear();
        s_version = 0;
    }

    private static int s_graderChecks;

    /// <summary>The ground under the zone's road points against the road's own height: ~0 only if the ghost heightmap carries the
    /// road terrain, and settling objects onto it means nothing if not.</summary>
    static partial void SayGhostGround(Vector2s zone)
    {
        if (Log == null || s_graderChecks >= 20) return;
        s_graderChecks++;
        int n = 0; double sum = 0, worst = 0;
        foreach (var point in RoadSpatialGrid.GetRoadPointsInZone(zone))
        {
            if (!point.IsRoad || !NaturalGround.Live(new Vector3(point.p.x, 0f, point.p.y), out float g)) continue;
            double d = FloatBits.Abs(g - point.h); n++; sum += d; worst = System.Math.Max(worst, d);
        }
        if (n > 0) DevBuild.Say($"[BAKE] zone {zone}: ghost ground vs road height over {n} points: mean {sum / n:F2} m, worst {worst:F2} m");
    }
}
