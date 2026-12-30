using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What there is to stand on along a surveyed route in the game now: the terrain, with the roads and the digging in it, and a road's or a player's
/// pieces no higher than <see cref="Over"/> over the route. A rock the road is carved through is none: the route goes through it
/// (<see cref="RoadRockProbe.Looking"/>, the clearing's own rule); one that stays is as solid as it is. Where nothing is loaded, the ground the world is
/// made with. Each place of the route is looked at once, and again when what is there may be another: more of the world there has loaded, its terrain
/// was changed, the network was, or a rock is found there that was not in the way before.
/// </summary>
internal static class RouteGround
{
    private const float Over = 1f, Under = 80f, Hill = 80f;
    /// <summary>A rock no higher than this over the ground, metres, does not hide what stands in it.</summary>
    private const float LowRock = 0.5f;
    private const float LookEvery = 0.5f;
    private const int Remembered = 2000;

    /// <summary>What was looked at in one zone, and how much of it was there (<see cref="ZoneObjects"/>).</summary>
    private sealed class Seen
    {
        internal int There;
        internal readonly Dictionary<(int x, int z, int y), float> Ground = new();
        internal readonly Dictionary<(int x, int z, int y), bool> Rock = new();
        internal readonly Dictionary<Vector2, float> Stakes = new();

        internal bool Forget()
        {
            bool any = Ground.Count + Rock.Count + Stakes.Count > 0;
            Ground.Clear();
            Rock.Clear();
            Stakes.Clear();
            return any;
        }
    }

    private static readonly Dictionary<Vector2s, Seen> s_zones = new();
    /// <summary>The route's zones whose terrain was changed since the last frame.</summary>
    private static readonly HashSet<Vector2s> s_changed = new();
    /// <summary>A rock's colliders and where each is, and where all of it is.</summary>
    private sealed class Body
    {
        internal readonly (Collider part, Bounds at)[] Parts;
        internal readonly Bounds At;

        internal Body(GameObject rock)
        {
            Parts = Array.ConvertAll(Array.FindAll(rock.GetComponentsInChildren<Collider>(), c => c.enabled), c => (c, c.bounds));
            if (Parts.Length > 0) At = Parts[0].at;
            foreach (var (_, at) in Parts) At.Encapsulate(at);
        }

        internal bool Is(Body other) => Parts.Length == other.Parts.Length && At == other.At;
    }

    /// <summary>The rocks the road is carved through, and those that stay in its way.</summary>
    private static Dictionary<GameObject, Body> s_carved = new(), s_kept = new();
    private static RoadRockProbe.Looking? s_looking;
    private static object? s_lookedFor;
    private static int s_lookedAt, s_loads, s_network;
    private static float s_nextLook;
    private static Vector2s s_player;

#if DEBUG
    /// <summary>What was found of the rocks in the route's way, a line each.</summary>
    internal static readonly List<string> Rocks = new();
#endif

    /// <summary>Changes whenever heights read before are not known to be the ones there now.</summary>
    internal static int Version { get; private set; }

    internal static void Forget()
    {
        s_zones.Clear();
        s_changed.Clear();
        (s_carved, s_kept) = (new(), new());
        (s_looking, s_lookedFor, s_nextLook) = (null, null, 0f);
#if DEBUG
        Rocks.Clear();
#endif
        Version++;
    }

    /// <summary>The terrain of the zone at <paramref name="zoneCentre"/> is made anew, dug or levelled.</summary>
    internal static void Changes(Vector3 zoneCentre)
    {
        if (s_zones.Count == 0) return;
        Vector2s zone = ZoneSystem.GetZone(zoneCentre);
        if (s_zones.ContainsKey(zone)) s_changed.Add(zone);
    }

    /// <summary>Looks which rocks stand in the way of a road that needs <paramref name="clearances"/> clear: once for each road, and again when more of
    /// its world has loaded, so much a frame as its time allows (<see cref="LookMs"/>). Until all is looked at, those found before count.
    /// <paramref name="zones"/>: those the road writes. Called each frame the route is shown.</summary>
    internal static void LookForRocks(IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones)
    {
        if (!ReferenceEquals(s_lookedFor, clearances) || s_lookedAt != s_loads)
            (s_lookedFor, s_lookedAt, s_looking) = (clearances, s_loads, new RoadRockProbe.Looking(clearances, zones));
        if (s_looking == null) return;
        long since = RoadRockStats.Now;
        for (int looked = 0; RoadRockPolicy.CarvesMoreThisFrame(looked, RoadRockStats.Ms(RoadRockStats.Now - since), LookMs); looked++)
        {
            if (s_looking.Next()) continue;
            Found(s_looking.Found());
            s_looking = null;
            return;
        }
    }

    private const double LookMs = 1.5;

    /// <summary>The rocks in the way are these: the heights about each that was not in it before, or no longer is, are looked at again.</summary>
    private static void Found(List<RoadRockProbe.Met> rocks)
    {
        Dictionary<GameObject, Body> carved = new(), kept = new();
#if DEBUG
        Rocks.Clear();
#endif
        foreach (RoadRockProbe.Met met in rocks)
        {
            (met.Taken ? carved : kept)[met.Rock] = new Body(met.Rock);
#if DEBUG
            Rocks.Add(met.Said);
            if (!met.Taken) DevBuild.Say($"[RouteMarks] A rock stays in the surveyed road's way: {met.Said}");
#endif
        }
        var others = new List<Bounds>();
        void Others(Dictionary<GameObject, Body> those, Dictionary<GameObject, Body> than)
        {
            foreach (var rock in those) if (!than.TryGetValue(rock.Key, out Body? same) || !same.Is(rock.Value)) others.Add(rock.Value.At);
        }
        Others(s_carved, carved);
        Others(carved, s_carved);
        Others(s_kept, kept);
        Others(kept, s_kept);
        (s_carved, s_kept) = (carved, kept);
        if (LookAgainAbout(others)) Version++;
    }

    private static readonly List<(int x, int z, int y)> s_about = new();

    /// <summary>Forgets the heights about each of <paramref name="rocks"/>, in the zones they reach; whether there were any.</summary>
    private static bool LookAgainAbout(List<Bounds> rocks)
    {
        bool any = false;
        foreach (var zone in s_zones)
        {
            Vector3 centre = ZoneSystem.GetZonePos(zone.Key);
            List<Bounds> here = rocks.FindAll(b => Mathf.Abs(b.center.x - centre.x) <= b.extents.x + HalfZone && Mathf.Abs(b.center.z - centre.z) <= b.extents.z + HalfZone);
            if (here.Count == 0) continue;
            Seen seen = zone.Value;
            s_about.Clear();
            foreach (var at in seen.Ground.Keys) if (here.Exists(b => Within(at, b))) s_about.Add(at);
            foreach (var at in seen.Rock.Keys) if (here.Exists(b => Within(at, b))) s_about.Add(at);
            foreach (var at in s_about) any |= seen.Ground.Remove(at) | seen.Rock.Remove(at);
            seen.Stakes.Clear();
        }
        return any;
    }

    /// <summary>Half a zone, and as much more as a height is remembered off its place.</summary>
    private const float HalfZone = 32.5f;

    private static bool Within((int x, int z, int y) at, Bounds b) =>
        at.x * 0.25f >= b.min.x - 0.25f && at.x * 0.25f <= b.max.x + 0.25f && at.z * 0.25f >= b.min.z - 0.25f && at.z * 0.25f <= b.max.z + 0.25f;

    /// <summary>The highest of <paramref name="rocks"/> at a place, from <paramref name="top"/> down over <paramref name="depth"/>.</summary>
    private static float? Highest(Dictionary<GameObject, Body> rocks, Vector3 at, float top, float depth)
    {
        float? highest = null;
        bool Over(Bounds b) => at.x >= b.min.x && at.x <= b.max.x && at.z >= b.min.z && at.z <= b.max.z && b.max.y >= top - depth;
        foreach (Body rock in rocks.Values)
        {
            if (!Over(rock.At)) continue;
            foreach (var (part, b) in rock.Parts)
            {
                if (part == null || !part.enabled || !Over(b)) continue;
                float from = Mathf.Min(top, b.max.y + 1f);
                if (part.Raycast(new Ray(new Vector3(at.x, from, at.z), Vector3.down), out RaycastHit hit, from - (top - depth)) && !(hit.point.y < highest)) highest = hit.point.y;
            }
        }
        return highest;
    }

    /// <summary>Called each frame a route or a stake is shown, before a height is asked: forgets those of zones whose terrain was changed, all where the network was, and looks from time to
    /// time whether more has loaded where one was asked before.</summary>
    internal static void Watch()
    {
        bool other = false;
        foreach (Vector2s zone in s_changed) if (s_zones.TryGetValue(zone, out Seen? dug)) other |= dug.Forget();
        s_changed.Clear();
        if (s_network != RoadSpatialGrid.RoadNetworkVersion)
        {
            s_network = RoadSpatialGrid.RoadNetworkVersion;
            foreach (Seen seen in s_zones.Values) other |= seen.Forget();
        }
        // Objects go and come as the player crosses into another zone.
        Vector2s player = RoadRockClearing.PlayerZone();
        if (Time.time >= s_nextLook || player != s_player)
        {
            s_player = player;
            s_nextLook = Time.time + LookEvery;
            foreach (var zone in s_zones)
            {
                int was = zone.Value.There, there = There(zone.Key, was);
                if (there == was)
                {
                    // The few stakes stand where a player may build or mine meanwhile.
                    zone.Value.Stakes.Clear();
                    continue;
                }
                zone.Value.There = there;
                other |= zone.Value.Forget();
                if (there > was) s_loads++;
            }
        }
        if (other) Version++;
    }

    /// <summary>How much of a zone is there now, which was so much (<see cref="ZoneObjects.There"/>).</summary>
    private static int There(Vector2s zone, int was = ZoneObjects.None) =>
        ZoneSystem.instance == null || ZNetScene.instance == null || ZNet.instance == null ? ZoneObjects.None
        : ZoneObjects.There(was, ZoneSystem.instance.IsZoneLoaded(zone), ZoneObjects.Kept(RoadRockClearing.PlayerZone(), zone, ZNet.instance.GetSyncedSimulationDistance(), ZoneSystem.instance),
            () => ZNetScene.instance.IsAreaReady(ZoneSystem.GetZonePos(zone)));

    /// <summary>The height of what there is to stand on at <paramref name="near"/>, about its height.</summary>
    internal static float At(Vector3 near) => Known(In(near).Ground, near, Now);

    /// <summary>Whether a post at <paramref name="foot"/> stands hidden within a rock that is still there and that the road will be carved through.</summary>
    internal static bool InRock(Vector3 foot) => Known(In(foot).Rock, foot, Rock);

    private static Seen In(Vector3 at)
    {
        Vector2s zone = ZoneSystem.GetZone(at);
        if (!s_zones.TryGetValue(zone, out Seen? seen)) s_zones[zone] = seen = new Seen { There = There(zone) };
        return seen;
    }

    private static T Known<T>(Dictionary<(int x, int z, int y), T> known, Vector3 at, Func<Vector3, T> look)
    {
        var key = (Mathf.RoundToInt(at.x * 4f), Mathf.RoundToInt(at.z * 4f), Mathf.RoundToInt(at.y));
        if (known.TryGetValue(key, out T was)) return was;
        if (known.Count >= Remembered) known.Clear();
        return known[key] = look(at);
    }

    /// <summary>Where a survey stake at <paramref name="at"/> stands: on the ground there, or on the road there is.</summary>
    internal static Vector3 Stake(Vector2 at)
    {
        Dictionary<Vector2, float> known = In(new Vector3(at.x, 0f, at.y)).Stakes;
        if (!known.TryGetValue(at, out float height)) known[at] = height = AimedStake(at).y;
        return new Vector3(at.x, height, at.y);
    }

    /// <summary><see cref="Stake"/> for one that moves with the player's aim: looked at now, and not remembered.</summary>
    internal static Vector3 AimedStake(Vector2 at) => new(at.x, Now(new Vector3(at.x, Unloaded(at), at.y)), at.y);

    /// <summary>Unloaded ground height shared with <see cref="RoadSuppliesGround"/> so stakes and Road Supplies agree on height where a zone is unloaded.</summary>
    private static float Unloaded(Vector2 at) => RoadSuppliesGround.Unloaded(at.x, at.y);

    private static int s_terrain, s_piece;
    private static int Layer(ref int mask, string name) => mask != 0 ? mask : mask = LayerMask.GetMask(name);

    /// <summary><see cref="At"/>, looked at now.</summary>
    private static float Now(Vector3 near)
    {
        if (!Physics.Raycast(near + Vector3.up * Hill, Vector3.down, out RaycastHit terrain, Hill + Under, Layer(ref s_terrain, "terrain"), QueryTriggerInteraction.Ignore))
            return Unloaded(new Vector2(near.x, near.z));
        float highest = terrain.point.y;
        if (Physics.Raycast(near + Vector3.up * Over, Vector3.down, out RaycastHit piece, Over + Under, Layer(ref s_piece, "piece"), QueryTriggerInteraction.Ignore))
            highest = Mathf.Max(highest, piece.point.y);
        return Highest(s_kept, near, near.y + Hill, Hill + Under) is float rock ? Mathf.Max(highest, rock) : highest;
    }

    private static bool Rock(Vector3 foot) => Highest(s_carved, foot, foot.y + Hill, Hill - LowRock) != null;
}
