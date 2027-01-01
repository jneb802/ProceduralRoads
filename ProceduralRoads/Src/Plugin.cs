using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ProceduralRoads
{
    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    public partial class ProceduralRoadsPlugin : BaseUnityPlugin
    {
        internal const string ModName = "ProceduralRoads";
        internal const string ModVersion = "2.0.2";
        internal const string Author = "warpalicious";
        internal const string ModGUID = Author + "." + ModName;
        private static string ConfigFileName = ModGUID + ".cfg";
        private static string ConfigFileFullPath = Paths.ConfigPath + Path.DirectorySeparatorChar + ConfigFileName;
        private readonly Harmony _harmony = new(ModGUID);

        /// <summary>The mod's log: a source BepInEx does not listen to itself, whose every line goes out through
        /// <see cref="AnyThreadLog"/> to the registered source (BepInEx's listeners run on the main thread only).</summary>
        public static readonly ManualLogSource ProceduralRoadsLogger = LogFront(BepInEx.Logging.Logger.CreateLogSource(ModName));

        private static ManualLogSource LogFront(ManualLogSource registered)
        {
            var front = new ManualLogSource(ModName);
            AnyThreadLog.SendTo(registered.Log);
            front.LogEvent += (_, e) => AnyThreadLog.Send(e.Level, e.Data);
            return front;
        }

        // Use only if you need them
        //private Sprite mySprite = null!;
        //private SpriteRenderer sr = null!;

        // Configuration entries
        public static ConfigEntry<ExistingWorldRoads> ExistingWorldFirstLoadRoads = null!;
        public static ConfigEntry<bool> IncludeBuiltInBridgeKits = null!;

        public void Awake()
        {
            // Lines logged on other threads wait for this one (AnyThreadLog).
            AnyThreadLog.MainThreadIsThis();
            // Register the metadata prefab with Jotunn FIRST - must happen before ZNetScene.Awake
            RegisterMetadataPrefab();
            
            bool saveOnSet = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;

            // Initialize configuration
            BindGenerationSettings(Config);

            // Locations level the ground under themselves when they are
            // placed; roads are built before that happens, so the generator
            // needs a way to ask what that ground will be.
            LocationPrefabLevelling.Install();
            PlacedLocationReader.Install();
            LocationsFirstLoad.Install();
            RoadGeneration_Patch.Install();
            ExistingWorldFirstLoadRoads = Config.Bind("Roads", "ExistingWorldFirstLoadRoads", ExistingWorldFirstLoad.DefaultSetting,
                "What happens the first time a world explored before it had roads loads with this mod. A new world, and a world " +
                "that already has its roads, always load as they are. Ask: the loading screen asks, recommending IncludeExplored; " +
                "a dedicated server, which has no screen, uses NewZonesOnly. IncludeExplored: backs the world up first, then " +
                "builds roads through the explored land too, going round every zone with player buildings or terrain edits, which " +
                "stay exactly as they are (road_connect joins your builds to the network). NewZonesOnly: builds the network but " +
                "lays it only in land explored from now on. Skip: builds no roads and leaves the world as it is (road_generate can " +
                "still build them later). Read once, on that first load." + ServerValue);
            ExistingWorldFirstLoad.Setting = ExistingWorldFirstLoadRoads.Value;
            ExistingWorldFirstLoadRoads.SettingChanged += (_, _) => ExistingWorldFirstLoad.Setting = ExistingWorldFirstLoadRoads.Value;
            ExistingWorldFirstLoad.CanAsk = () => RoadLifecycleManager.HostHasScreen;
            ExistingWorldFirstLoad.Backup = WorldBackup.Make;
            ExistingWorldFirstLoad.SaveNow = WorldBackup.SaveNow;
            ExistingWorldFirstLoad.Tell = text => MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, text);

            IncludeBuiltInBridgeKits = Config.Bind("Bridges", "IncludeBuiltInBridgeKits",
                BridgeKits.BuiltInCustomBridgeKits.DefaultEnabled,
                "Opt-in: enable ProceduralRoads' 26 built-in parametric bridge & viaduct kits (17 Nordic Biome Bridge kits + " +
                "9 Community Bridge kits inspired by Val-Con 2026 Showcase, NineByte Adventure Map / RPGWorld, and Vanillaheim 2026). " +
                "Disabled by default so existing worlds use only classic built-in bridges and viaducts." + ServerValue);
            BridgeKits.BuiltInCustomBridgeKits.Enabled = IncludeBuiltInBridgeKits.Value;
            // A change during a generation is applied at the next one's start or the world's reset (BuiltInCustomBridgeKits.Apply).
            IncludeBuiltInBridgeKits.SettingChanged += (_, _) =>
            {
                BridgeKits.BuiltInCustomBridgeKits.Enabled = IncludeBuiltInBridgeKits.Value;
                if (!RoadNetworkGenerator.IsGenerating) BridgeKits.BuiltInCustomBridgeKits.Apply();
            };

            DevBuild.ReadSwitches();

            // The road network's points to the clients that read them (RoadNetworkSync): registered before Game.Start.
            RoadNetworkSync.Register(peer => PeerFormat.Of(peer.m_rpc));

            Assembly assembly = Assembly.GetExecutingAssembly();
            _harmony.PatchAll(assembly);
            SetupWatcher();

            Analytics.Init(Config, ModGUID, ModVersion);
            // Every entry is bound: the 1.x settings 2.0 removed are taken out of the file.
            DropRemovedSettings(Config);


            if (saveOnSet)
            {
                Config.SaveOnConfigSet = saveOnSet;
                Config.Save();
            }
        }

        private void Start()
        {
            // The built-in parametric bridge & viaduct kits as the setting says, on the main thread before road generation starts.
            BridgeKits.BuiltInCustomBridgeKits.Apply();
        }

        /// <summary>
        /// Register the metadata prefab with Jotunn's PrefabManager.
        /// This creates an empty, invisible GameObject that will be used to store road data.
        /// Must be called before ZNetScene.Awake so the prefab is registered in time.
        /// </summary>
        private void RegisterMetadataPrefab()
        {
            // Create an empty GameObject - no mesh, no collider, completely invisible
            var prefab = new GameObject(RoadNetworkGenerator.MetadataPrefabName);

            // Added to an active object, the ZNetView would run Awake at once, find
            // no ZDOMan yet and destroy itself. The prefab would then have no
            // ZNetView: every copy the game made for the saved metadata ZDO left
            // the ZDO unclaimed ("ZDO ... not used when creating object"), so it
            // was made again the next frame, leaking an object each time.
            // Inactive while the component is added, then parented under Jotunn's
            // inactive prefab container, the prefab never wakes; copies do.
            prefab.SetActive(false);
            var nview = prefab.AddComponent<ZNetView>();
            nview.m_persistent = true;

            // Wrap in CustomPrefab and register with Jotunn
            var customPrefab = new CustomPrefab(prefab, false);
            PrefabManager.Instance.AddPrefab(customPrefab);
            prefab.SetActive(true);

            DevBuild.Say($"Registered metadata prefab: {RoadNetworkGenerator.MetadataPrefabName}");
        }

        /// <summary>
        /// A copy of the configured custom names for callers of the original public API.
        /// </summary>
        public static HashSet<string> GetConfigLocationNames() => new(RoadRules.FromConfig().CustomLocations.Names);

        /// <summary>A copy of the configured required names.</summary>
        public static HashSet<string> GetConfigRequiredNames() => new(RoadRules.FromConfig().RequiredLocations.Names);

        private float m_nextTerrainSweep;
        private float m_nextWriteLine;
        private string? m_leavingShown;
        private readonly LoadingScreenPace m_screen = new(() => (QualitySettings.vSyncCount, Application.targetFrameRate),
            (vsync, rate) => { QualitySettings.vSyncCount = vsync; Application.targetFrameRate = rate; });
        private float m_nextLeavingLine;

        // Road terrain the zone-spawn path missed (see RoadTerrainModifier.SweepUnstamped).
        private void Update()
        {
            AnyThreadLog.Drain();
            RoadLifecycleManager.Tick();
            // The staged queue (StagedIslands.Tick): where the players are; none yet while a host with a screen has not spawned
            // (between Play now and its spawn nothing starts), except while the host waits to play on its starting area
            // (RoadLifecycleManager.WaitingToPlay): then the islands are built under the panel, nobody in the world yet.
            // Its frames flex the background island's workers (RoadParallel.Frame, BackgroundBudget), each change said:
            // a pause or a resume at Info, a change of the worker count at Debug. Not while the loading screen is held to its own
            // pace (LoadingScreenPace): nobody plays, and its frames say nothing of the game's.
            m_screen.Frame(RoadLifecycleManager.HostHasScreen && StagedIslands.Holds
                && (StagedIslands.StartingAreaPending || RoadLifecycleManager.WaitingToPlay));
            if (StagedIslands.Holds)
            {
                bool wasPaused = RoadParallel.Paused;
                if (!m_screen.Held && RoadParallel.Frame(Time.unscaledDeltaTime, StagedIslands.Running != null) is string budget)
                {
                    if (RoadParallel.Paused != wasPaused) ProceduralRoadsLogger.LogInfo(budget);
                    else DevBuild.Say(budget);
                }
                // While the run's starting area is still built (StagedIslands.StartingAreaPending) nobody is in the world: the islands
                // left for later start beside it as before any player is in.
                StagedIslands.Tick(StagedIslands.StartingAreaPending ? System.Array.Empty<(float x, float z)>()
                    : RoadLifecycleManager.HostHasScreen && Player.m_localPlayer == null && !RoadLifecycleManager.WaitingToPlay
                    ? null : RoadRockPolicy.PlayerReferences());
            }
            // A logout or quit waiting for the background islands to stop (StagedLogout): said on screen, then let go on.
            if (StagedLogout.Message is string leaving)
            {
                if (leaving != m_leavingShown || Time.unscaledTime >= m_nextLeavingLine)
                {
                    if (MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, leaving, showDespiteHiddenHUD: true, log: false);
                    m_leavingShown = leaving;
                    m_nextLeavingLine = Time.unscaledTime + 2f;
                }
            }
            else m_leavingShown = null;
            StagedLogout.Tick();
            if (RoadLifecycleManager.HoldsTheNetwork && RoadLifecycleManager.HasNetwork && !RoadLifecycleManager.IsGenerating)
            {
                ManualRoads.FindIslandsAhead(RoadRules.OfNetwork);
                RoadNetworkPersistence.SaveAhead(RoadNetworkGenerator.NetworkDirty);
            }
            ManualRoads.Tick();
            RoadTopologyService.Tick();
            RoadGenerationStatusSync.Tick();
            RoadGenerationPanel.Synchronize();
            if (DevBuild.Built && Time.unscaledTime >= m_nextWriteLine)
            {
                // The terrain writer's minute line (RoadTerrainModifier.WriteStats), when it wrote any zone: debug
                // information, as the rock pass's timing line is.
                bool first = m_nextWriteLine == 0f;
                m_nextWriteLine = Time.unscaledTime + RoadTerrainModifier.WriteStats.Period;
                if (!first && RoadTerrainModifier.WriteStats.TakeLine() is string line) DevBuild.Say(line);
            }
            if (Time.time < m_nextTerrainSweep) return;
            m_nextTerrainSweep = Time.time + 3f;
            if (RoadLifecycleManager.WritesTheNetwork)
                RoadTerrainModifier.SweepUnstamped();
        }

        // Rocks clipping the roads, on their own half-second cadence (RoadRockClearing).
        private void LateUpdate()
        {
            RoadRockClearing.Tick(RoadRules.OfNetwork);
        }

        private void OnDestroy()
        {
            RoadGenerationPanel.Clear();
            ConnectPanel_Patch.Clear();
            RoadGenerationStatusSync.Reset();
            ExistingWorldChoicePanel.Clear();
            RoadLifecycleManager.CancelAndDrain();
            AnyThreadLog.Drain();
            Config.Save();
        }

        private void SetupWatcher()
        {
            FileSystemWatcher watcher = new(Paths.ConfigPath, ConfigFileName);
            watcher.Changed += ReadConfigValues;
            watcher.Created += ReadConfigValues;
            watcher.Renamed += ReadConfigValues;
            watcher.IncludeSubdirectories = true;
            watcher.SynchronizingObject = ThreadingHelper.SynchronizingObject;
            watcher.EnableRaisingEvents = true;
        }

        private void ReadConfigValues(object sender, FileSystemEventArgs e)
        {
            if (!File.Exists(ConfigFileFullPath)) return;
            ReloadSettings(Config);
        }


    }
}
