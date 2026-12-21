using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// When the mod decides whether to load a saved road network or build a new
/// one.
///
/// Getting this wrong is expensive and silent: a world that already had roads
/// generates a second network over the top of the one it saved, and the player
/// never learns that the first is gone. The decision
/// cannot be taken on the locations event alone: reading an old-format save sets
/// ZoneSystem's LocationsGenerated, and that setter raises
/// GenerateLocationsCompleted from inside ZNet's load routine, before the
/// routine has returned and before the mod can rely on finding anything.
///
/// So the decision waits for both halves -- locations ready, and the world's
/// data read -- and is taken by whichever arrives last. These tests hold that
/// in both arrival orders, which is not academic: a saved world raises the
/// locations event during its own load, a fresh one long afterwards.
///
/// Valheim 1.0 added a third case that looks like neither. Its chunked loader
/// (ZoneSystem.Load) writes the LocationsGenerated field directly instead of
/// through the property setter, so the event is not raised early -- it is not
/// raised at all. The other two doors survive on 1.0 and still raise it: a new
/// world's location coroutine, and ZoneSystem.LoadOld, which is what 1.0 runs
/// the first time a player opens a world saved before they updated. The last
/// two tests cover the silent door, and hold that it still does not excuse the
/// world-data gate.
/// </summary>
public class LoadDecisionTests : System.IDisposable
{
    private static void SetWorldDataLoaded(bool value) =>
        typeof(RoadLifecycleManager)
            .GetField("m_worldDataLoaded", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, value);

    private static ZoneSystem FillLocations(ZoneSystem zones)
    {
        (string name, float x, float z)[] locations =
        {
            ("StartTemple", 0f, 0f),
            ("Eikthyrnir", -220f, -120f),
            ("GDKing", 260f, 140f),
            ("Crypt4", -120f, 240f),
        };
        foreach ((string name, float x, float z) location in locations)
        {
            TestLocations.Add(zones, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(location.x, 0f, location.z),
                m_location = new ZoneSystem.ZoneLocation
                {
                    m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(location.name),
                    m_exteriorRadius = 16f,
                },
            });
        }
        return zones;
    }

    /// <summary>
    /// The ZDOs the world would have loaded, held back until the test says
    /// they have arrived. Removing the metadata ZDO from ZDOMan is exactly
    /// what "the world's data is not in memory yet" means to the real search,
    /// so these tests exercise FindMetadataZDO for real rather than a stub.
    /// </summary>
    private readonly List<ZDO> m_heldBack = new();

    private readonly ValheimWorldScope _world = new ValheimWorldScope();

    /// <summary>A world as the game hands one over: the generator reset, the
    /// mod subscribed, nothing decided yet.</summary>
    private ZoneSystem SetUp(bool savedNetworkExists)
    {
        _world.WithWorld(new SyntheticWorld { HasRiver = false, HasMountain = false }).WithZdos().WithZoneSystem().WithNetwork(server: true);
        SetWorldDataLoaded(false);
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();

        ZoneSystem zones = FillLocations(ZoneSystem.instance!);


        if (savedNetworkExists)
        {
            // A previous session's network, written through the real save path
            // so the bytes and the metadata ZDO are the ones the mod makes.
            List<Vector2> path = new();
            for (int i = -6; i <= 6; i++)
                path.Add(new Vector2(i * 8f, 0f));
            RoadSpatialGrid.AddRoadPath(path, 4f, WorldGenerator.instance, RoadRules.Plain);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            // No crossings and no bridges on this straight road: the decision
            // under test is load-or-generate, not what the network contains.
            RoadNetworkPersistence.SaveGlobalRoadData(
                new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());

            // Now start the session over, with that world on "disk" but not
            // yet read: the metadata ZDO is held back until the test says the
            // world's data has arrived.
            m_heldBack.AddRange(ZDOMan.instance.Zdos);
            ZDOMan.instance.Zdos.Clear();
            RoadNetworkPersistence.Reset();
            RoadSpatialGrid.Clear();
            RoadNetworkGenerator.Reset();
        }

        RoadLifecycleManager.OnZoneSystemStart(zones);
        return zones;
    }

    /// <summary>
    /// The world's data finishing loading: its ZDOs enter ZDOMan, and then
    /// ZNet's world load returns. In that order, as in the game.
    /// </summary>
    private void WorldDataArrives()
    {
        ZDOMan.instance!.Zdos.AddRange(m_heldBack);
        m_heldBack.Clear();
        RoadLifecycleManager.OnWorldDataLoaded();
    }

    public void Dispose()
    {
        SetWorldDataLoaded(false);
        m_heldBack.Clear();
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _world.Dispose();
    }

    [Fact]
    public void TheLocationsEventAloneDecidesNothing()
    {
        // The moment the bug happened in: the event fires during the world's
        // own load, before its data is in memory. Deciding here is what buried
        // the saved network.
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        zones.LocationsGenerated = true;

        Assert.False(RoadNetworkGenerator.RoadsGenerated,
            "a network was generated before the world's data had been read");
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }

    [Fact]
    public void TheSavedNetworkIsLoadedOnceTheWorldsDataArrives()
    {
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        zones.LocationsGenerated = true;
        WorldDataArrives();

        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO, "the saved network was not loaded");
        Assert.False(RoadNetworkGenerator.RoadsGenerated, "a network was generated over the saved one");
    }

    [Fact]
    public void AClientThatSeesTheLocationsAndTheSavedNetworkHoldsNoNetwork()
    {
        ZoneSystem zones = SetUp(savedNetworkExists: true);
        _world.WithNetwork(server: false);

        zones.LocationsGenerated = true;
        WorldDataArrives();
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);

        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.False(RoadLifecycleManager.IsGenerating);
    }

    [Fact]
    public void AClientAskedToGenerateRoadsOrRegenerateAnIslandHoldsNoNetwork()
    {
        // road_generate and road_regen_islands ask the same server check as the load decision.
        ZoneSystem zones = SetUp(savedNetworkExists: false);
        _world.WithNetwork(server: false);
        zones.LocationsGenerated = true;

        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain, force: true);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.False(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.Plain, Vector3.zero, out string summary));
        Assert.Contains("only on the server", summary);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }

    [Fact]
    public void TheWorldsDataArrivingFirstAlsoWorks()
    {
        // A freshly created world generates its locations long after the world
        // data is read, so the signals arrive the other way round.
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        WorldDataArrives();
        Assert.False(RoadNetworkGenerator.RoadsAvailable, "decided before the locations were ready");

        zones.LocationsGenerated = true;

        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO);
    }

    [Fact]
    public void AWorldWithNoSavedNetworkGeneratesOne()
    {
        // The other half: waiting must not mean never building.
        ZoneSystem zones = SetUp(savedNetworkExists: false);

        zones.LocationsGenerated = true;
        WorldDataArrives();

        Assert.True(RoadLifecycleManager.IsGenerating);
        Assert.True(System.Threading.SpinWait.SpinUntil(() =>
        { RoadLifecycleManager.Tick(); return !RoadLifecycleManager.IsGenerating; }, 10000));
        Assert.True(RoadNetworkGenerator.RoadsGenerated, "a world with no saved roads did not get any");
        Assert.False(RoadNetworkGenerator.RoadsLoadedFromZDO);
    }

    [Fact]
    public void WorldDataArrivingBeforeZoneSystemStartIsNotForgotten()
    {
        ZoneSystem zones = SetUp(savedNetworkExists: false);
        RoadLifecycleManager.OnZoneSystemDestroy(zones);
        RoadLifecycleManager.OnWorldDataLoaded();
        RoadLifecycleManager.OnZoneSystemStart(zones);
        zones.LocationsGenerated = true;
        Assert.True(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.True(System.Threading.SpinWait.SpinUntil(() =>
        { RoadLifecycleManager.Tick(); return !RoadLifecycleManager.IsGenerating; }, 10000));
        Assert.True(RoadNetworkGenerator.RoadsGenerated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadyLocationsAndWorldDataBeforeZoneStartAreReplayedAfterInitialization(bool saved)
    {
        ZoneSystem zones = SetUp(savedNetworkExists: saved);
        RoadLifecycleManager.OnZoneSystemDestroy(zones);
        zones.LoadLocationsGeneratedFromSave(true);
        WorldDataArrives();
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        RoadLifecycleManager.OnZoneSystemStart(zones);
        if (saved)
        {
            Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO);
            Assert.False(RoadLifecycleManager.IsGenerating);
        }
        else
        {
            Assert.True(RoadLifecycleManager.IsGenerating);
            Assert.True(System.Threading.SpinWait.SpinUntil(() =>
            { RoadLifecycleManager.Tick(); return !RoadLifecycleManager.IsGenerating; }, 10000));
            Assert.True(RoadNetworkGenerator.RoadsGenerated);
        }
    }

    [Fact]
    public void PlayerSpawnIsTheBackstopWhenTheWorldLoadHookDoesNot()
    {
        // Not every path goes through ZNet's server world load, so spawning is
        // the last chance to decide. This covers the host: the test hands the
        // world's ZDOs over before spawning, which is what a host has by then.
        // It says nothing about a client, where the road metadata may not have
        // replicated yet -- that case is not covered here or anywhere.
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        zones.LocationsGenerated = true;
        Assert.False(RoadNetworkGenerator.RoadsAvailable);

        ZDOMan.instance!.Zdos.AddRange(m_heldBack);
        m_heldBack.Clear();
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);

        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO);
    }

    [Fact]
    public void TheDecisionIsTakenOnlyOnce()
    {
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        zones.LocationsGenerated = true;
        WorldDataArrives();
        WorldDataArrives();
        ZDOMan.instance!.Zdos.AddRange(m_heldBack);
        m_heldBack.Clear();
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);

        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO);
        Assert.False(RoadNetworkGenerator.RoadsGenerated);
    }

    [Fact]
    public void UnloadingTheWorldForgetsThatItsDataWasRead()
    {
        // Otherwise the next world inherits the flag and decides on the first
        // signal it gets, which is the bug again by another route.
        ZoneSystem zones = SetUp(savedNetworkExists: true);
        zones.LocationsGenerated = true;
        WorldDataArrives();
        Assert.True(RoadNetworkGenerator.RoadsAvailable);

        RoadLifecycleManager.OnZoneSystemDestroy(zones);

        bool stillLoaded = (bool)typeof(RoadLifecycleManager)
            .GetField("m_worldDataLoaded", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
        Assert.False(stillLoaded, "the next world would decide before its own data was read");
    }

    [Fact]
    public void TheChunkedLoaderSetsTheFlagWithoutAnEventAndTheSavedNetworkStillLoads()
    {
        // Valheim 1.0's chunked loader does not go through the property setter
        // that raises GenerateLocationsCompleted -- ZoneSystem.Load writes
        // m_locationsGenerated straight from the save. Subscribing early does
        // not help: the handler is already waiting and is never called. If the
        // decision waited on the event, an existing world would sit here for
        // ever and the player would find their roads gone.
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        bool eventFired = false;
        zones.GenerateLocationsCompleted += () => eventFired = true;

        zones.LoadLocationsGeneratedFromSave(true);   // the 1.0 load path
        Assert.False(eventFired, "1.0 raises nothing when a world is read from disk");
        Assert.False(RoadNetworkGenerator.RoadsAvailable, "decided before the world's data was read");

        WorldDataArrives();

        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO, "the saved network was not loaded");
        Assert.False(RoadNetworkGenerator.RoadsGenerated, "a network was generated over the saved one");
    }

    [Fact]
    public void TheFlagArrivingWithoutTheWorldsDataDecidesNothing()
    {
        // The gate that must survive the 1.0 fix. Locations being in place says
        // nothing about whether the world's ZDOs have been read, and the saved
        // network lives in a ZDO -- so deciding on the flag alone would look for
        // it before anything was in memory, find nothing, and build over it.
        // This is the same trap as TheLocationsEventAloneDecidesNothing, reached
        // through 1.0's door instead of the legacy one.
        ZoneSystem zones = SetUp(savedNetworkExists: true);

        zones.LoadLocationsGeneratedFromSave(true);

        Assert.False(RoadNetworkGenerator.RoadsGenerated,
            "a network was generated before the world's data had been read");
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }

    /// <summary>A saved network this build cannot read, in the forms that happen.</summary>
    private static byte[] Unreadable(string kind)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        if (kind == "version 99") { w.Write(99); w.Write(0); return ms.ToArray(); }
        // This build's own format holding one bad point.
        w.Write(RoadSpatialGrid.SavedFormat); w.Write(RoadSpatialGrid.SavedEncoding); w.Write(1);
        w.Write(0); w.Write(0); w.Write(1);
        w.Write(1f); w.Write(2f);
        w.Write(kind == "width 0" ? 0f : 4f);
        w.Write(kind == "NaN height" ? float.NaN : 40f);
        w.Write(false); w.Write(false); w.Write(false); w.Write(false); w.Write(false); w.Write(0);
        w.Write(0);
        w.Write((byte)0); w.Write(0f);
        return ms.ToArray();
    }

    [Theory]
    [InlineData("version 99")]
    [InlineData("NaN height")]
    [InlineData("width 0")]
    public void AnUnreadableSavedNetworkIsNeverReplaced(string kind)
    {
        List<string> log = _world.CaptureLog();
        try { NeverReplaced(kind); }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }

        // The error says why: the format and encoding read, and the check that failed.
        string expected = kind switch
        {
            "version 99" => "cannot read (format 99, encoding 99: a format this build does not know",
            "NaN height" => "cannot read (format 4, encoding 8: point 0 of cell (0,0) has position (1,2), width 4, height NaN",
            "width 0" => "cannot read (format 4, encoding 8: point 0 of cell (0,0) has position (1,2), width 0, height 40",
            _ => throw new System.ArgumentException(kind),
        };
        Assert.Contains(log, l => l.Contains(expected));
    }

    private void NeverReplaced(string kind)
    {
        ZoneSystem zones = SetUp(savedNetworkExists: true);
        int globalData = "ProceduralRoads_GlobalData".GetStableHashCode();
        ZDO metadata = m_heldBack.Single(z => z.GetPrefab() == RoadNetworkPersistence.MetadataPrefabName.GetStableHashCode());
        byte[] bad = Unreadable(kind);
        metadata.Set(globalData, bad);
        byte[] saved = (byte[])metadata.GetByteArray(globalData)!.Clone();
        Assert.True(RoadNetworkGenerator.GenerateOnLoad, "with generation at load off this test would prove nothing");

        zones.LocationsGenerated = true;
        WorldDataArrives();
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);

        Assert.True(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.False(RoadNetworkGenerator.RoadsGenerated, "a network was generated over the saved one");
        Assert.False(RoadLifecycleManager.IsGenerating, "a network is being generated over the saved one");
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, metadata.GetByteArray(globalData));
    }

    /// <summary>The roads subscribe to a world from the first of the mods' ZoneSystem.Start postfixes: one that throws before it
    /// would leave the load decision waiting forever. The patch is not compiled here (Harmony): its attributes are read from
    /// its source, as the write paths' guards are (ClientNetworkSyncTests.EveryWritePathAsksTheWriteOwner).</summary>
    [Fact]
    public void TheZoneSystemStartPostfixRunsFirst()
    {
        string file = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Patches", "ZoneSystem_Patch.cs");
        string code = System.Text.RegularExpressions.Regex.Replace(OwnerLiteralTests.Code(File.ReadAllText(file)), @"\s+", " ");
        Assert.Contains("[HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.Start))] public static class ZoneSystem_Start_Patch { " +
            "[HarmonyPostfix] [HarmonyPriority(Priority.First)] public static void Postfix(ZoneSystem __instance) " +
            "{ RoadLifecycleManager.OnZoneSystemStart(__instance); }", code);
    }
}
