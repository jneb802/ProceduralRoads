using BepInEx.Configuration;

namespace ProceduralRoads
{
    public partial class ProceduralRoadsPlugin
    {
        /// <summary>An On/Off entry of the .cfg (Analytics.Enabled, Roads.GenerateAllRoadsFirst).</summary>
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
        public static ConfigEntry<Toggle> GenerateAllRoadsFirst = null!;

        // Player Road Extensions ([PlayerRoadExtensions]) — bound separately from BindGenerationSettings.
        public static ConfigEntry<bool> PlayerRoadExtensionsEnabled = null!;
        public static ConfigEntry<float> PlayerRoadMaxExtensionLength = null!;
        public static ConfigEntry<int> PlayerRoadMaxGuideMarks = null!;
        public static ConfigEntry<bool> PlayerRoadWeathered = null!;
        public static ConfigEntry<float> PlayerRoadCostMultiplier = null!;
        public static ConfigEntry<int> PlayerRoadUndoWindowSeconds = null!;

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

            GenerateAllRoadsFirst = config.Bind("Roads", "GenerateAllRoadsFirst", RoadRules.Default.GenerateAllRoadsFirst ? Toggle.On : Toggle.Off,
                "Off: wait only for the starter island before playing or joining. Other islands build in the background, nearest first. " +
                "On: build every island before play. IncludeExplored always builds every island first. " +
                "This applies when roads are first generated. A saved queue always resumes in the background." + ServerValue);
        }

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
            GenerateAllRoadsFirst = GenerateAllRoadsFirst != null ? GenerateAllRoadsFirst.Value == Toggle.On : rules.GenerateAllRoadsFirst,
        };

        /// <summary>Binds the <c>[PlayerRoadExtensions]</c> entries (Awake), separate from generation settings so
        /// existing world generation config remains untouched.</summary>
        internal static void BindPlayerRoadExtensionSettings(ConfigFile config)
        {
            const string section = "PlayerRoadExtensions";
            var d = PlayerRoadSettings.Default;

            PlayerRoadExtensionsEnabled = config.Bind(section, "Enabled", d.Enabled,
                "Enable survival player road extensions via the Hoe Mark Road tool. On by default; when false, the Hoe " +
                "Mark Road tool and player road RPCs are disabled with zero per-frame cost." + ServerValue);

            PlayerRoadMaxExtensionLength = config.Bind(section, "MaxExtensionLength", d.MaxExtensionLength,
                $"Maximum length (metres) of a single player road extension (0 = unlimited; minimum positive cap is {PlayerRoadSettings.MinPositiveExtensionLength:F0} m)." + ServerValue);

            PlayerRoadMaxGuideMarks = config.Bind(section, "MaxGuideMarks", d.MaxGuideMarks,
                new ConfigDescription("Most survey stakes a player may place for one road." + ServerValue,
                    new AcceptableValueRange<int>(PlayerRoadSettings.MinGuideMarks, PlayerRoadSettings.MaxAllowedGuideMarks)));

            PlayerRoadWeathered = config.Bind(section, "Weathered", PlayerRoadSettings.DefaultWeathered,
                "Whether bridges and staircases on player-built roads spawn weathered/ruined (false = pristine fresh construction)." + ServerValue);

            PlayerRoadCostMultiplier = config.Bind(section, "CostMultiplier", d.CostMultiplier,
                new ConfigDescription("Multiplier applied to all base material costs for player road extensions (0 = free)." + ServerValue,
                    new AcceptableValueRange<float>(PlayerRoadSettings.MinCostMultiplier, PlayerRoadSettings.MaxCostMultiplier)));

            PlayerRoadUndoWindowSeconds = config.Bind(section, "PlayerUndoWindowSeconds", d.PlayerUndoWindowSeconds,
                new ConfigDescription("Grace window in seconds after building during which a player may undo their single most recently built road (-1 = disabled, 0 = unlimited time)." + ServerValue,
                    new AcceptableValueRange<int>(PlayerRoadSettings.MinUndoWindowSeconds, PlayerRoadSettings.MaxUndoWindowSeconds)));

            System.EventHandler onPlayerRoadConfigChanged = (_, _) =>
            {
                PlayerRoadSettings.InvalidateConfigCache();
#if !ROADS_TESTS
                PlayerRoadSync.BroadcastPolicyToPeers();
#endif
            };
            PlayerRoadExtensionsEnabled.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadMaxExtensionLength.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadMaxGuideMarks.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadWeathered.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadCostMultiplier.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadUndoWindowSeconds.SettingChanged += onPlayerRoadConfigChanged;
            PlayerRoadSettings.InvalidateConfigCache();
        }

        /// <summary>Builds <see cref="PlayerRoadSettings"/> from the bound <c>[PlayerRoadExtensions]</c> entries.</summary>
        internal static PlayerRoadSettings ConfiguredPlayerRoadExtensions(PlayerRoadSettings defaults) => (new PlayerRoadSettings
        {
            Enabled = PlayerRoadExtensionsEnabled != null ? PlayerRoadExtensionsEnabled.Value : defaults.Enabled,
            MaxExtensionLength = PlayerRoadMaxExtensionLength != null ? PlayerRoadMaxExtensionLength.Value : defaults.MaxExtensionLength,
            MaxGuideMarks = PlayerRoadMaxGuideMarks != null ? PlayerRoadMaxGuideMarks.Value : defaults.MaxGuideMarks,
            CostMultiplier = PlayerRoadCostMultiplier != null ? PlayerRoadCostMultiplier.Value : defaults.CostMultiplier,
            PlayerUndoWindowSeconds = PlayerRoadUndoWindowSeconds != null ? PlayerRoadUndoWindowSeconds.Value : defaults.PlayerUndoWindowSeconds,
            WeatheredStructures = PlayerRoadWeathered != null ? PlayerRoadWeathered.Value : defaults.WeatheredStructures,
        }).Sanitized();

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
                DevBuild.Say("ReadConfigValues called");
                config.Reload();
            }
            catch (System.Exception e)
            {
                ProceduralRoadsLogger.LogError($"There was an issue loading your {System.IO.Path.GetFileName(config.ConfigFilePath)}: {e.Message}");
                ProceduralRoadsLogger.LogError("Please check your config entries for spelling and format!");
            }
        }
    }
}
