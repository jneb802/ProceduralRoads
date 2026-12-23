using BepInEx.Configuration;

namespace ProceduralRoads
{
    public partial class ProceduralRoadsPlugin
    {
        /// <summary>An On/Off entry of the .cfg (Analytics.Enabled, Roads.StagedGeneration).</summary>
        public enum Toggle
        {
            On = 1,
            Off = 0
        }

        public static ConfigEntry<Heightmap.Biome> ExcludedDestinationBiomes = null!;
        public static ConfigEntry<int> IslandRoadPercentage = null!;
        public static ConfigEntry<int> WorldDestinationBudget = null!;
        public static ConfigEntry<ProceduralRoads.IslandSelectionMode> IslandSelectionMode = null!;
        public static ConfigEntry<string> CustomLocations = null!;
        public static ConfigEntry<string> RequiredLocations = null!;
        public static ConfigEntry<bool> WeatheredStructures = null!;
        public static ConfigEntry<Toggle> StagedGeneration = null!;
        public static ConfigEntry<int> StagedFirstLoadRadius = null!;
        public static ConfigEntry<bool> RoadClutter = null!;
        public static ConfigEntry<ClutterDensity> ClutterDensity = null!;
        public static ConfigEntry<bool> ClutterAllowArches = null!;
        public static ConfigEntry<bool> ClutterAllowLights = null!;
        public static ConfigEntry<bool> ClutterAllowSigns = null!;
        public static ConfigEntry<bool> ClutterUseBuiltInPack = null!;
        public static ConfigEntry<string> ClutterDisabledIds = null!;

        /// <summary>When a generation entry takes effect, said in each one's description (the one home of that sentence).</summary>
        private const string NextGeneration = " Takes effect the next time roads are generated: a new world's first load, " +
            "road_generate, road_regen_islands, or a manual road command (road_connect, road_path, road_mark build). Roads already " +
            "built are not changed, and a generation already running keeps the value it started with.";

        /// <summary>Whose value counts in multiplayer, said in every roads description: only the server (or hosting player)
        /// generates and builds roads (RoadLifecycleManager.HoldsTheNetwork), so a client's .cfg is never read for them.</summary>
        internal const string ServerValue = " In multiplayer only the server's (or host's) value is used; players' own settings are ignored.";

        /// <summary>Binds the .cfg's generation entries (Awake): the settings <see cref="Configured"/> puts on a run's record, their
        /// shipped values read from <see cref="RoadRules.Default"/>.</summary>
        internal static void BindGenerationSettings(ConfigFile config)
        {
            IslandRoadPercentage = config.Bind("Roads", "IslandRoadPercentage", RoadRules.Default.IslandRoadPercentage,
                new ConfigDescription("How many of the world's islands get roads, as a percentage of all islands. The starter island " +
                    "is always one of them (when it has a location to connect); IslandSelectionMode picks the rest among islands with " +
                    $"at least {RoadNetworkSelection.MinimumDestinationsPerIsland} possible destinations, and an island holding one of the " +
                    "RequiredLocations is added on top. A boss altar does not add its island. Raise it for roads on more islands: " +
                    "generation takes longer and, since the islands share WorldDestinationBudget by land area, each gets fewer " +
                    "destinations. Lower it for fewer islands with more destinations each. 0 turns road generation off completely, " +
                    "starter island and required locations included." + NextGeneration + ServerValue,
                    new AcceptableValueRange<int>(0, 100)));

            WorldDestinationBudget = config.Bind("Roads", "WorldDestinationBudget", RoadRules.Default.WorldDestinationBudget,
                new ConfigDescription("About how many destinations (dungeons, villages, ruins, boss altars and other locations) the " +
                    "roads connect across the whole world: a target, not an exact count. The selected islands share it by land area, " +
                    $"each getting at least {RoadNetworkSelection.MinimumDestinationsPerIsland} even when that goes over the target. " +
                    "Required locations always count past it, an island with too few locations leaves its share unused, and a " +
                    "destination the road rules cannot reach gets no road. Higher: more roads, longer generation and loading. Lower: " +
                    "fewer roads, faster generation. To spread the same number over fewer islands, lower IslandRoadPercentage." +
                    NextGeneration + ServerValue,
                    new AcceptableValueRange<int>(50, 2000)));

            IslandSelectionMode = config.Bind("Roads", "IslandSelectionMode", RoadRules.Default.IslandSelection,
                "Which islands make up IslandRoadPercentage. It never changes how many islands or destinations there are, and the " +
                "starter island is always included. Random: a draw fixed by the world seed, larger islands more likely. " +
                "LargestFirst: the largest islands. RandomBiomeEqualSpread: the seeded draw, keeping the chosen land about equal " +
                "across Meadows, Black Forest, Swamp, Mountains, Plains and Mistlands. LargestFirstBiomeEqualSpread: the largest " +
                "islands with that same balance. In the balanced modes a biome listed in ExcludedDestinationBiomes is left out, and a " +
                "biome with no island left gives its share to the others." + NextGeneration + ServerValue);

            CustomLocations = config.Bind("Locations", "CustomLocations", "",
                "Extra location types roads may connect, beside the vanilla ones: a comma-separated list of location names, " +
                "for example locations added by Expand World Data or another mod. Names must match exactly, upper and lower case " +
                "included. A listed location competes for destinations like any other; to make sure one gets a road, use " +
                "RequiredLocations. Example: Runestone_Boars,Runestone_Greydwarfs,MerchantCamp." + NextGeneration + ServerValue);

            RequiredLocations = config.Bind("Locations", "RequiredLocations", "",
                "Location names (comma-separated, exact case) always chosen as destinations wherever they are placed, whatever " +
                "WorldDestinationBudget allows; an island holding one always gets roads, even when IslandRoadPercentage did not " +
                "pick it. A listed name counts as a custom location too, so it need not be repeated in CustomLocations. It still " +
                "needs a route the road rules allow, ExcludedDestinationBiomes still applies, and IslandRoadPercentage 0 still turns " +
                "roads off. Every island this adds lengthens generation. Example: MWL_Port1,MWL_Port2." + NextGeneration + ServerValue);

            ExcludedDestinationBiomes = config.Bind("Locations", "ExcludedDestinationBiomes", RoadRules.Default.ExcludedBiomes,
                "Biomes whose locations are never chosen as destinations, RequiredLocations and locations other mods register " +
                "included. Roads may still pass through these biomes on the way somewhere else. List several biomes separated by " +
                "commas; None allows every biome. The default lists AshLands and DeepNorth: their islands hold no other biome, so " +
                "with the default list roads do not reach those islands at all." + NextGeneration + ServerValue);

            WeatheredStructures = config.Bind("Structures", "Weathered", RoadRules.Default.Weathered,
                "Whether road structures (bridges, Dvergr viaducts, and staircases) are built as old ruins that players can repair: " +
                "bridges and viaducts with some deck, railing and support pieces missing and every piece worn like a vanilla ruin's, " +
                "and staircases with every piece worn the same way and some railing missing (never a piece that holds anything up). " +
                "When false, structures are laid whole and at full health (a bridge's gap for boats stays open either way). " +
                "Takes effect the next time a world's roads are generated (a new world's first load, or road_generate), and is " +
                "saved with them: a world that already has roads keeps the wear it was generated with, for structures not built " +
                "yet, islands rebuilt by road_regen_islands and roads added by the manual road commands alike." + ServerValue);

            StagedGeneration = config.Bind("Roads", "StagedGeneration", RoadRules.Default.StagedGeneration ? Toggle.On : Toggle.Off,
                "On: a new world's first load builds the roads of the starter island and the islands within " +
                "StagedFirstLoadRadius of the spawn, then lets players in while every other island's roads are built in the " +
                "background (the same roads as Off, only built later). Off: every island's roads are built under the loading " +
                "screen, before play. " +
                "This applies to dedicated servers, where it is Off by default; a world hosted from the game (single player, or a " +
                "player hosting) always works as On, with Play now on the loading screen (waiting there builds every island " +
                "first). A first load that builds through land explored before (ExistingWorldFirstLoadRoads IncludeExplored) " +
                "builds every island first either way. " +
                "While islands are being built, road_generate and road_regen_islands are refused, and the manual road commands " +
                "work only on islands already built; road_staged says what is left. " +
                "A world saved, quit or crashed with islands still waiting finishes them in the background when it loads again, " +
                "whatever this says; a game or mod update starts the islands that were in progress again." + FirstLoadOnly + ServerValue);

            StagedFirstLoadRadius = config.Bind("Roads", "StagedFirstLoadRadius", (int)RoadRules.Default.StagedFirstLoadRadius,
                new ConfigDescription("Used by every hosted world's first load and with StagedGeneration On on a dedicated server: how far from the spawn, in metres, an island's nearest " +
                    "land may be for its roads to be built on the first load, before play. The starter island is always built " +
                    "then; 0 builds it alone. Larger: more islands ready when you arrive, a longer first load. Smaller: a quicker " +
                    "first load, more islands built in the background." + FirstLoadOnly + ServerValue,
                    new AcceptableValueRange<int>(0, 20000)));

            RoadClutterConfig rc = RoadRules.Default.Clutter;
            RoadClutter = config.Bind("RoadClutter", "RoadClutter", rc.Enabled,
                "Place opt-in roadside clutter and scenery (mileposts, cairns, signposts, arches, lights) in newly generated road zones only " +
                "(already-explored zones are not retroactively populated). Off by default. Purely post-generation; never alters road routes, " +
                "stairs, or crossing geometry." + NextGeneration + ServerValue);

            ClutterDensity = config.Bind("RoadClutter", "ClutterDensity", rc.Density,
                "Density scale for roadside clutter when RoadClutter is enabled: Off (disables placement), Sparse, Normal, or Rich." +
                NextGeneration + ServerValue);

            ClutterAllowArches = config.Bind("RoadClutter", "ClutterAllowArches", rc.AllowArches,
                "Allow over-road gateway arches where full vertical headroom and straight-road checks pass. Off by default." +
                NextGeneration + ServerValue);

            ClutterAllowLights = config.Bind("RoadClutter", "ClutterAllowLights", rc.AllowLights,
                "Allow roadside torches and braziers along approaches and bridge entries. Off by default." +
                NextGeneration + ServerValue);

            ClutterAllowSigns = config.Bind("RoadClutter", "ClutterAllowSigns", rc.AllowSigns,
                "Allow directional signposts at meaningful road forks (arrows and rounded distances only)." +
                NextGeneration + ServerValue);

            ClutterUseBuiltInPack = config.Bind("RoadClutter", "ClutterUseBuiltInPack", rc.UseBuiltInVanillaPack,
                "Enable the built-in vanilla roadside scenery pack alongside any installed mod/JSON packs." +
                NextGeneration + ServerValue);

            ClutterDisabledIds = config.Bind("RoadClutter", "ClutterDisabledIds", rc.DisabledIds,
                "Comma-separated list of clutter pack GUIDs or rule IDs disabled by the host without editing mod files." +
                NextGeneration + ServerValue);
        }

        /// <summary>When the staged-generation entries take effect, said in each one's description (the one home of that
        /// sentence): they shape only a world's first network, and a world whose islands are still being built finishes them
        /// with the values it started with.</summary>
        private const string FirstLoadOnly = " Read when a world's roads are first built (a new world's first load). A world " +
            "whose islands are still being built finishes them with the values it started with.";

        /// <summary>The .cfg's generation entries put on <paramref name="rules"/>: the one reader of their values, called only through
        /// <see cref="RoadRules.FromConfig"/> (a game entry, on the main thread). An entry not bound (the unit suite) leaves its
        /// field as it is.</summary>
        internal static RoadRules Configured(RoadRules rules) => rules with
        {
            IslandRoadPercentage = IslandRoadPercentage != null ? IslandRoadPercentage.Value : rules.IslandRoadPercentage,
            WorldDestinationBudget = WorldDestinationBudget != null ? WorldDestinationBudget.Value : rules.WorldDestinationBudget,
            IslandSelection = IslandSelectionMode != null ? IslandSelectionMode.Value : rules.IslandSelection,
            ExcludedBiomes = ExcludedDestinationBiomes != null ? ExcludedDestinationBiomes.Value : rules.ExcludedBiomes,
            CustomLocations = CustomLocations != null ? LocationNames.Parse(CustomLocations.Value) : rules.CustomLocations,
            RequiredLocations = RequiredLocations != null ? LocationNames.Parse(RequiredLocations.Value) : rules.RequiredLocations,
            Weathered = WeatheredStructures != null ? WeatheredStructures.Value : rules.Weathered,
            StagedGeneration = StagedGeneration != null ? StagedGeneration.Value == Toggle.On : rules.StagedGeneration,
            StagedFirstLoadRadius = StagedFirstLoadRadius != null ? StagedFirstLoadRadius.Value : rules.StagedFirstLoadRadius,
            Clutter = rules.Clutter with
            {
                Enabled = RoadClutter != null ? RoadClutter.Value : rules.Clutter.Enabled,
                Density = ClutterDensity != null ? ClutterDensity.Value : rules.Clutter.Density,
                AllowArches = ClutterAllowArches != null ? ClutterAllowArches.Value : rules.Clutter.AllowArches,
                AllowLights = ClutterAllowLights != null ? ClutterAllowLights.Value : rules.Clutter.AllowLights,
                AllowSigns = ClutterAllowSigns != null ? ClutterAllowSigns.Value : rules.Clutter.AllowSigns,
                UseBuiltInVanillaPack = ClutterUseBuiltInPack != null ? ClutterUseBuiltInPack.Value : rules.Clutter.UseBuiltInVanillaPack,
                DisabledIds = ClutterDisabledIds != null ? ClutterDisabledIds.Value : rules.Clutter.DisabledIds,
            },
        };

        /// <summary>The 1.x settings 2.0 removed: a 1.x player's .cfg still holds them, and BepInEx writes a key no entry binds back
        /// into the file forever, with no description, so the file would show a setting that does nothing.</summary>
        internal static readonly ConfigDefinition[] RemovedReleasedSettings =
        {
            new("Roads", "RoadWidth"), new("Roads", "PathfindingMaxIterations"), new("Roads", "MaxLocationsPerIsland"),
        };

        /// <summary>Removes <see cref="RemovedReleasedSettings"/> from <paramref name="config"/> (Awake, after every entry is
        /// bound): only those keys, from the values BepInEx keeps for keys no entry binds (its private OrphanedEntries), then
        /// saves the file when one was there. Any other unbound key is left as it is. Returns how many were removed.</summary>
        internal static int DropRemovedSettings(ConfigFile config)
        {
            var orphans = typeof(ConfigFile).GetProperty("OrphanedEntries",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(config)
                as System.Collections.Generic.IDictionary<ConfigDefinition, string>;
            if (orphans == null)
            {
                ProceduralRoadsLogger.LogWarning("Could not read the config's unused keys; the removed 1.x settings stay in the file.");
                return 0;
            }
            int removed = 0;
            foreach (ConfigDefinition setting in RemovedReleasedSettings)
                if (orphans.Remove(setting)) removed++;
            if (removed > 0) config.Save();
            return removed;
        }

        /// <summary>The .cfg read again after it changed on disk (the file watcher). The next generation reads the entries
        /// (RoadRules.FromConfig); a running one keeps its record. A file that cannot be read is said so, with why.</summary>
        internal static void ReloadSettings(ConfigFile config)
        {
            try
            {
                ProceduralRoadsLogger.LogDebug("ReadConfigValues called");
                config.Reload();
            }
            catch (System.Exception e)
            {
                ProceduralRoadsLogger.LogError($"There was an issue loading your {System.IO.Path.GetFileName(config.ConfigFilePath)}: {e.Message}");
                ProceduralRoadsLogger.LogError("Please check your config entries for spelling and format!");
            }
        }

        /// <summary>The validation switches (DebugSwitches), read once at Awake: not settings.</summary>
        internal static void ReadDebugSwitches()
        {
            RoadNetworkGenerator.GenerateOnLoad = DebugSwitches.Flag("GENERATE_ROADS_ON_LOAD", true);
            // How many islands may be built at once. Unset is what the mod
            // does on its own -- one fewer than the machine reports -- and 1
            // is the fully serial path. A validation switch for measuring
            // worker counts against each other, not a setting: the right
            // number is a property of the machine, not of the player's taste.
            RoadParallel.Configured = DebugSwitches.Count("ISLAND_WORKERS", 0, 0, 256);
            // A machine of this many MB in all, for measuring a small machine's island admission on a large one
            // (GenerationMemory.SimulatedMachineBytes). A validation switch, not a setting: unset is the machine as it is.
            GenerationMemory.SimulatedMachineBytes = DebugSwitches.Count("MEMORY_LIMIT_MB", 0, 0, 1 << 22) * (1L << 20);
        }
    }
}
