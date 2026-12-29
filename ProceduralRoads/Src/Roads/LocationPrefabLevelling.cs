using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using SoftReferenceableAssets;

namespace ProceduralRoads;

/// <summary>
/// Reads a location's levelling off its prefab, for LocationLevelling.
///
/// This is the engine half and is deliberately kept out of the pure sources:
/// it loads assets and walks Unity components, neither of which the test suite
/// can stand up. Everything it decides is a fact about the prefab; what that
/// means for a road is decided in LocationLevelling, which is tested.
///
/// A prefab is read once; only its copied operation values are kept. A world
/// has thousands of location instances and only dozens of distinct prefabs. Anything that goes wrong is
/// recorded as "this prefab levels nothing", which puts the road back on the
/// natural terrain under its own end - the behaviour before any of this.
/// </summary>
public static partial class LocationPrefabLevelling
{
    // Concurrent: the game fills a miss on the main thread while an island staged generation builds reads it (its lookups
    // closed, LocationLevelling.Sealed).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<LevelOp>> m_byPrefab = new();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> m_terrainRadius = new();

    /// <summary>One networked part <paramref name="view"/> of a location prefab standing at the origin, unturned (<see cref="Part"/>):
    /// its place, its own prefab (as its ZDO names it: the prefab name's stable hash) and its SnapToGround's offset, if it has one.</summary>
    internal static Part PartOf(ZNetView view)
    {
        SnapToGround snap = view.GetComponent<SnapToGround>();
        return new Part(view.gameObject.transform.position, Utils.GetPrefabName(view.gameObject).GetStableHashCode(), snap != null ? snap.m_offset : null);
    }

    /// <summary>Wire this up as LocationLevelling's source. Called from the plugin.</summary>
    public static void Install()
    {
        LoadBehind = LoadBehindTheGame;
        LocationLevelling.Source = OpsAt;
        LocationLevelling.PlacementHeightSource = PlacementHeightAt;
        LocationLevelling.FacesDownhillSource = FacesDownhillAt;
        // The same guarded door as Reset() uses.
        LocationLevelling.ResetPlacements = LocationPlacementHeights.Clear;
        LocationPlacementHeights.Source = SavedPlacements;
        LocationLevelling.Prime = PrimeSynchronously;
        RoadLocationProtection.Source = Footprints;
        LocationLevelling.PrimeIncremental=PrimeSteps;
        LocationLevelling.PrimeFootprints=PrimeFootprintSteps;
        LocationLevelling.CanPrimeIncrementally=()=>LocationLevelling.Prime==PrimeSynchronously && BuiltInSources();
    }

    private static bool BuiltInSources()=>RoadLocationProtection.Source==Footprints && LocationPlacementHeights.Source==SavedPlacements;
    private static void PrimeSynchronously()
    {
        if(!BuiltInSources())
        {
            LocationPlacementHeights.Read(); RoadLocationProtection.Prime();
            return;
        }
        using var preparation=new RoadPreparation(PrimeSteps);
        preparation.Drain();
    }

    private static IEnumerable<bool> PrimeSteps(RoadPreparation preparation)
    {
        foreach(var step in FootprintSteps(preparation)) yield return step;
        if(!LocationPlacementHeights.HasBeenRead && ZDOMan.instance!=null)
        {
            var objects=ZDOMan.instance.m_objectsByID.Values.ToArray();
            preparation.BeginStage("Reading saved location placements",objects.Length,"saved objects"); yield return true;
            var placements=new List<(Vector2 centre,float height)>();
            foreach(var zdo in objects)
            {
                if(TryPlacement(zdo,out var placement)) placements.Add(placement);
                if(preparation.Checkpoint()) yield return true;
            }
            preparation.BeginStage("Indexing saved location placements",placements.Count,"placements"); yield return true;
            foreach(var step in LocationPlacementHeights.SetSteps(placements,preparation)) yield return step;
        }
    }

    /// <summary>
    /// The location footprint index built over frames, as the first part of <see cref="PrimeSteps"/>, where it is not built
    /// yet and the built-in sources are installed (<see cref="LocationLevelling.CanPrimeIncrementally"/>); nothing
    /// otherwise. The locations placed before their roads (LocationsFirstLoad) build it before they are read: reading the first
    /// asked the index (its keep-out edge), which then read every location prefab of the world in that one frame, 54 s
    /// with a mod's 181 prefabs.
    /// </summary>
    internal static IEnumerable<bool> PrimeFootprintSteps(RoadPreparation preparation)
    {
        if(LocationLevelling.CanPrimeIncrementally?.Invoke()!=true) yield break;
        foreach(var step in FootprintSteps(preparation)) yield return step;
    }

    private static IEnumerable<bool> FootprintSteps(RoadPreparation preparation)
    {
        // Copy live collections before retaining an iterator across Unity frames.
        var locations=RoadLocationProtection.InstalledButUnprepared ? ZoneSystem.instance?.GetLocationList()?.ToArray() : null;
        if(locations!=null && locations.Length>0)
        {
            preparation.BeginStage("Finding the world's locations",locations.Length,"locations"); yield return true;
            var distinct=new List<ZoneSystem.ZoneLocation>();
            var names=new HashSet<string>();
            foreach(var location in locations)
            {
                if(names.Add(location.m_location.m_prefab.name)) distinct.Add(location.m_location);
                if(preparation.Checkpoint()) yield return true;
            }
            LocationMeasurements? pending = RestoreMeasurements(distinct);
            preparation.BeginStage("Reading the world's locations",distinct.Count,"kinds"); yield return true;
            foreach(var location in distinct)
            {
                // ForPrefab fully releases its temporary asset before control is yielded.
                ForPrefab(location);
                preparation.Checkpoint(); yield return true;
            }
            SaveMeasurements(pending, distinct);
            preparation.BeginStage("Measuring the world's locations",locations.Length,"locations"); yield return true;
            var footprints=new List<RoadLocationProtection.Footprint>(locations.Length);
            foreach(var location in locations)
            {
                footprints.Add(FootprintAt(location));
                if(preparation.Checkpoint()) yield return true;
            }
            preparation.BeginStage("Mapping the world's locations",footprints.Count,"locations"); yield return true;
            foreach(var step in RoadLocationProtection.SetSteps(footprints,preparation)) yield return step;
        }
    }

    private static IEnumerable<RoadLocationProtection.Footprint>? Footprints()
    {
        if (ZoneSystem.instance == null) return null;
        var locations = ZoneSystem.instance.GetLocationList();
        if (locations == null || locations.Count == 0) return null;
        List<ZoneSystem.ZoneLocation> distinct = locations.Select(i => i.m_location)
            .GroupBy(l => l.m_prefab.name).Select(g => g.First()).ToList();
        LocationMeasurements? pending = RestoreMeasurements(distinct);
        foreach (ZoneSystem.ZoneLocation location in distinct) ForPrefab(location);
        SaveMeasurements(pending, distinct);
        return locations.Select(FootprintAt).ToList();
    }

    private static bool incomplete;

    private static LocationMeasurements? RestoreMeasurements(List<ZoneSystem.ZoneLocation> locations)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || incomplete || locations.Count == 0) return null;
        try
        {
            IEnumerable<string> inputs = locations.Select(l => $"location:{l.m_prefab.m_assetID}:{l.m_prefab.name}")
                .Concat(BepInEx.Bootstrap.Chainloader.PluginInfos.Values.Select(p => $"mod:{p.Metadata.GUID}:{p.Metadata.Version}"))
                .Append("game:" + typeof(ZNet).Module.ModuleVersionId)
                .Append("roads:" + typeof(LocationMeasurements).Module.ModuleVersionId);
            LocationMeasurements cache = new(BepInEx.Paths.CachePath, ZNet.instance.GetWorldUID(), inputs,
                BepInEx.Paths.PluginPath, BepInEx.Paths.ConfigPath);
            var saved = cache.Read();
            if (saved == null || saved.Count != locations.Count || locations.Any(l => !saved.ContainsKey(l.m_prefab.name)))
                return cache;
            // Mods may edit a live prefab in memory. Inspect those through ForPrefab as usual.
            int reused = 0;
            foreach (ZoneSystem.ZoneLocation location in locations)
            {
                string name = location.m_prefab.name;
                if (m_byPrefab.ContainsKey(name) || location.m_prefab.IsLoaded) continue;
                m_terrainRadius[name] = saved[name].Radius;
                m_byPrefab[name] = saved[name].Ops;
                reused++;
            }
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"[LOAD] Reused measurements for {reused} of {saved.Count} location types");
        }
        catch (Exception e) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Measuring locations again: {e.Message}"); }
        return null;
    }

    private static void SaveMeasurements(LocationMeasurements? cache, List<ZoneSystem.ZoneLocation> locations)
    {
        if (cache == null || incomplete) return;
        try { cache.Save(locations.Select(l => l.m_prefab.name), m_terrainRadius, m_byPrefab); }
        catch (Exception e) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Could not save location measurements: {e.Message}"); }
    }

    public static void Reset()
    {
        if (LocationLevelling.Sealed)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(
                "levelling data was asked to clear while roads were being generated; refused");
            return;
        }
        incomplete = false;
        m_byPrefab.Clear(); m_terrainRadius.Clear();
        LocationPlacementHeights.Clear();
        RoadLocationProtection.Reset();
    }

    /// <summary>Every LocationProxy in the saved world, as a centre and the
    /// height it stands at. One pass over the ZDO table; the store decides
    /// when, and holds the result.</summary>
    private static IEnumerable<(Vector2 centre, float height)>? SavedPlacements()
    {
        if (ZDOMan.instance == null) return null;
        var found = new List<(Vector2, float)>();
        foreach(var zdo in ZDOMan.instance.m_objectsByID.Values)
            if(TryPlacement(zdo,out var placement)) found.Add(placement);
        return found;
    }

    private static RoadLocationProtection.Footprint FootprintAt(ZoneSystem.LocationInstance location)
    {
        string name=location.m_location.m_prefab.name;
        m_terrainRadius.TryGetValue(name,out float terrainRadius);
        m_byPrefab.TryGetValue(name,out IReadOnlyList<LevelOp>? ops);
        float exterior=location.m_location.m_exteriorRadius, whole=Mathf.Max(exterior,terrainRadius);
        return new RoadLocationProtection.Footprint(Centre(location),
            whole,LocationLevelling.ArrivalReach(ops,exterior,whole));
    }
    private static readonly int LocationProxyHash="LocationProxy".GetStableHashCode();
    private static bool TryPlacement(ZDO zdo,out (Vector2 centre,float height) placement)
    {
        placement=default;
        if(zdo.GetPrefab()!=LocationProxyHash) return false;
        Vector3 position=zdo.GetPosition();
        placement=(new Vector2(position.x,position.z),position.y);
        return true;
    }

    private static float? PlacementHeightAt(Vector2 centre) => LocationPlacementHeights.At(centre);

    private static IReadOnlyList<LevelOp>? OpsAt(Vector2 centre) =>
        LocationAt(centre, out ZoneSystem.LocationInstance inst, out _) ? ForPrefab(inst.m_location) : null;

    /// <summary>The prefab of the location at <paramref name="centre"/> asked for behind the game (<see cref="ReadLoaded"/>).</summary>
    private static (Func<bool> loading, Action release)? LoadBehindTheGame(Vector2 centre, bool levellingOnly)
    {
        if (AssetBundleLoader.Instance is not { } loader || !LocationOf(centre, out ZoneSystem.LocationInstance at) && !LocationAt(centre, out at, out _)) return null;
        var prefab = at.m_location.m_prefab;
        if (!prefab.IsValid || prefab.IsLoaded || levellingOnly && m_byPrefab.ContainsKey(prefab.name)) return null;
        if (!loader.m_assetIDToLoaderIndex.TryGetValue(prefab.m_assetID, out int index)) return null;
        uint before = loader.m_assetLoaders[index].ReferenceCount;
        try { prefab.LoadAsync(); }
        catch (Exception e)
        {
            // Left to the read itself, which says what it could not read.
            DevBuild.Say($"Could not load {prefab.name} behind the game: {e.GetType().Name}");
            if (loader.m_assetLoaders[index].ReferenceCount > before) prefab.Release();
            return null;
        }
        return (() => prefab.IsLoading, () => prefab.Release());
    }

    /// <summary>
    /// The terrain modifiers a placed location really has. A location's parts are
    /// switched on or off at random as it is placed (RandomSpawn, RandomObject), so the
    /// prefab lists more than any one placement keeps: a frost cave's lists 10, the
    /// two placed ones had 7 and 8, and rebuilt from all 10 the ground in front of one
    /// is 8.9 m off. The draw is the game's own, replayed: ZoneSystem.SpawnLocation
    /// seeds Random with the placement's seed (saved on its LocationProxy), then randomizes
    /// each enabled RandomSpawn and then each RandomObject at its placed position, in that
    /// order; the location then appears with the modifiers left active. Main thread only;
    /// the prefab (its transform and every object's active flag), Random's state and the
    /// location's cached biome are all put back. The location is the one whose identity is
    /// <paramref name="centre"/> (<see cref="LocationOf"/>): a placed location is held by it.
    /// Null when the prefab cannot be read. <paramref name="whileDrawn"/>, if given, reads the prefab as the draw left it (at the
    /// origin, unturned, the placement's parts active), before it is put back: the reader's own static rocks
    /// (PlacedLocationReader.LocationRocks).
    /// </summary>
    public static IReadOnlyList<LevelOp>? PlacedOps(Vector2 centre, int seed, Vector3 pos, Quaternion rot, Action<GameObject, ZNetView[]>? whileDrawn = null)
    {
        if (ZoneSystem.instance == null) return null;
        if (!LocationOf(centre, out ZoneSystem.LocationInstance placedAt)) return null;
        ZoneSystem.ZoneLocation location = placedAt.m_location;
        var ops = new List<LevelOp>();
        try
        {
            var reference = location.m_prefab;
            var loader = AssetBundleLoader.Instance;
            int index = loader.m_assetIDToLoaderIndex[reference.m_assetID];
            bool read = TemporaryAssetRead.Read(
                () => loader.m_assetLoaders[index].ReferenceCount,
                () => reference.Load(),
                () => reference.Release(),
                () =>
            {
                GameObject asset = reference.Asset;
                if (asset == null) return false;
                Location component = asset.GetComponent<Location>();
                ZNetView[] views = Utils.GetEnabledComponentsInChildren<ZNetView>(asset);
                RandomSpawn[] spawns = Utils.GetEnabledComponentsInChildren<RandomSpawn>(asset);
                RandomObject[] objects = Utils.GetEnabledComponentsInChildren<RandomObject>(asset);
                // Every object's own active flag, to put back exactly: switching a part off also
                // switches off the networked objects under it, and Reset does not switch them back
                // on (the game does, from its own list). Left off, the next draw on this prefab --
                // ours or the game's own -- saw different parts.
                Transform[] all = asset.GetComponentsInChildren<Transform>(true);
                var active = new bool[all.Length];
                for (int i = 0; i < all.Length; i++) active[i] = all[i].gameObject.activeSelf;
                foreach (RandomSpawn spawn in spawns) spawn.Prepare();
                Vector3 position = asset.transform.position;
                Quaternion rotation = asset.transform.rotation;
                UnityEngine.Random.State state = UnityEngine.Random.state;
                Heightmap.Biome biome = component != null ? component.m_biome : Heightmap.Biome.None;
                asset.transform.position = Vector3.zero;
                asset.transform.rotation = Quaternion.identity;
                try
                {
                    var parts = new Part[views.Length];
                    for (int i = 0; i < views.Length; i++) parts[i] = PartOf(views[i]);
                    SetParts(location.m_prefab.name, parts);
                    UnityEngine.Random.InitState(seed);
                    foreach (RandomSpawn spawn in spawns) spawn.Randomize(pos + rot * spawn.gameObject.transform.position, component);
                    foreach (RandomObject obj in objects) obj.Randomize(pos + rot * obj.gameObject.transform.position, component);
                    foreach (TerrainModifier modifier in asset.GetComponentsInChildren<TerrainModifier>(false))
                    {
                        if (!modifier.enabled || (!modifier.m_level && !modifier.m_smooth)) continue;
                        Vector3 local = modifier.transform.position;
                        ops.Add(new LevelOp(local.x, local.z, local.y + modifier.m_levelOffset,
                            modifier.m_level ? modifier.m_levelRadius : 0f, modifier.m_square,
                            modifier.m_smooth ? modifier.m_smoothRadius : 0f, modifier.m_smoothPower, modifier.m_sortOrder));
                    }
                    whileDrawn?.Invoke(asset, views);
                }
                finally
                {
                    // As SpawnLocation ends: Reset each, then switch its networked objects back on;
                    // then every flag as it was.
                    foreach (RandomSpawn spawn in spawns) spawn.Reset();
                    foreach (RandomObject obj in objects) obj.Reset();
                    foreach (ZNetView view in views) view.gameObject.SetActive(true);
                    for (int i = 0; i < all.Length; i++)
                        if (all[i] != null && all[i].gameObject.activeSelf != active[i]) all[i].gameObject.SetActive(active[i]);
                    UnityEngine.Random.state = state;
                    if (component != null) component.m_biome = biome;
                    asset.transform.position = position;
                    asset.transform.rotation = rotation;
                }
                return true;
            });
            if (!read) LocationLevelling.WarnUnread(location.m_prefab.name, PlacingNotKnown);
            return read ? ops : null;
        }
        catch (Exception e) when (e is not RoadParallel.NeedsThisThread)
        {
            LocationLevelling.WarnUnread(location.m_prefab.name, PlacingNotKnown, e);
            return null;
        }
    }

    private const string PlacingNotKnown = "how it is placed is not known, so it may get no road",
        LevelNotKnown = "roads to it end on the natural ground";

    private static bool FacesDownhillAt(Vector2 centre)
    {
        return LocationAt(centre, out ZoneSystem.LocationInstance inst, out _) && inst.m_location.m_slopeRotation;
    }

    private static IReadOnlyList<LevelOp> ForPrefab(ZoneSystem.ZoneLocation location)
    {
        string name = location.m_prefab.name;
        if (m_byPrefab.TryGetValue(name, out IReadOnlyList<LevelOp> cached))
            return cached;
        // Past this point lies an AssetBundle read and two writes into shared
        // dictionaries. Neither may happen on an island worker. A prefab that
        // could not be read is remembered as an EMPTY list by the catch below,
        // so a miss here means the prefab was never offered to preparation at
        // all -- not that reading it failed.
        if (LocationLevelling.RefuseAfterSealing(name)) return System.Array.Empty<LevelOp>();

        var ops = new List<LevelOp>();
        float terrainRadius = 0f;
        try
        {
            var reference = location.m_prefab;
            var loader = AssetBundleLoader.Instance;
            int index = loader.m_assetIDToLoaderIndex[reference.m_assetID];
            bool read = TemporaryAssetRead.Read(
                () => loader.m_assetLoaders[index].ReferenceCount,
                () => reference.Load(),
                () => reference.Release(),
                () =>
            {
                GameObject asset = reference.Asset;
                if (asset == null) return false;
                // Offsets are taken against the prefab's own root rather than
                // assumed to be zero: a prefab authored off its origin would
                // otherwise report every operation as concentric.
                Vector3 root = asset.transform.position;
                foreach (TerrainModifier modifier in asset.GetComponentsInChildren<TerrainModifier>(true))
                {
                    Vector3 local = modifier.transform.position - root;
                    float reach = modifier.m_level ? modifier.m_levelRadius : 0f;
                    if (modifier.m_smooth) reach = Mathf.Max(reach, modifier.m_smoothRadius);
                    if (modifier.m_paintCleared) reach = Mathf.Max(reach, modifier.m_paintRadius);
                    // Rotation-independent enclosure, including square corners
                    // and off-centre smoothing/paint beyond the exterior radius.
                    terrainRadius = Mathf.Max(terrainRadius, LocationLevelling.ModifierReach(local.x, local.z, reach, modifier.m_square));
                    // Smoothing-only modifiers too (radius 0): a frost cave carries six, out to
                    // 26 m, and its ground cannot be rebuilt without them.
                    if (!modifier.m_level && !modifier.m_smooth) continue;
                    ops.Add(new LevelOp(local.x, local.z, local.y + modifier.m_levelOffset,
                        modifier.m_level ? modifier.m_levelRadius : 0f, modifier.m_square,
                        modifier.m_smooth ? modifier.m_smoothRadius : 0f, modifier.m_smoothPower, modifier.m_sortOrder));
                }
                return true;
            });
            if (!read) { incomplete = true; LocationLevelling.WarnUnread(name, LevelNotKnown); }
        }
        catch (Exception e) when (e is not RoadParallel.NeedsThisThread)
        {
            incomplete = true;
            LocationLevelling.WarnUnread(name, LevelNotKnown, e);
            ops.Clear();
        }

        m_terrainRadius[name] = terrainRadius;
        m_byPrefab[name] = ops;
        return ops;
    }
}
