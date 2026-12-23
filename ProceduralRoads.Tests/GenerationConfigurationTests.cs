using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The .cfg's generation entries and the record (step 6): the entries are read only by RoadRules.FromConfig, at a game
/// entry, onto their own fields of the record the run then holds.</summary>
public class GenerationConfigurationTests
{
    /// <summary>The generation entries the .cfg binds: exactly these nine (a removed entry bound again fails here).</summary>
    [Fact]
    public void TheGenerationEntriesAreExactlyTheKeptOnes()
    {
        using var config = new TestConfig();
        var keys = config.File.Keys.Select(k => k.Section + "." + k.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Locations.CustomLocations", "Locations.ExcludedDestinationBiomes", "Locations.RequiredLocations", "Roads.IslandRoadPercentage", "Roads.IslandSelectionMode", "Roads.StagedFirstLoadRadius", "Roads.StagedGeneration", "Roads.WorldDestinationBudget", "Structures.Weathered" }, keys);
    }

    /// <summary>The settings decided away before release are not bound (an old config's entry is an ignored orphan): the search
    /// budget is <see cref="RoadConstants.PathfindingMaxIterations"/>, replacements always run, no road goes to Hildir's quest
    /// locations, the per-island cap gave way to <see cref="RoadRules.WorldDestinationBudget"/>, and a machine short of memory is
    /// served by the island admission.</summary>
    [Fact]
    public void TheRemovedSettingsAreNotBound()
    {
        string[] removed = { "PathfindingMaxIterations", "ReplaceUnreachableLocations", "LowMemoryGeneration", "AttemptRoadsToHildirQuestLocations", "MaxLocationsPerIsland" };
        var fields = typeof(ProceduralRoadsPlugin).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(ConfigEntry<>)).Select(f => f.Name).ToList();
        foreach (string name in removed) Assert.DoesNotContain(name, fields);
        Assert.Equal(30000, RoadRules.Default.PathfindingMaxIterations);
    }

    /// <summary>Each entry reaches its own field of the record a game entry builds, and nothing else: with the entries at their
    /// shipped values the record is the ambient one, and with every entry changed only the nine fields differ. Staged generation is off unless the .cfg turns it on.</summary>
    [Fact]
    public void EachEntryReachesItsOwnFieldOnly()
    {
        using var config = new TestConfig();
        Assert.Equal(RoadRules.Ambient, RoadRules.FromConfig());
        Assert.Equal(RoadRules.Default, ProceduralRoadsPlugin.Configured(RoadRules.Default));

        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 71;
        ProceduralRoadsPlugin.WorldDestinationBudget.Value = 600;
        ProceduralRoadsPlugin.IslandSelectionMode.Value = IslandSelectionMode.LargestFirst;
        ProceduralRoadsPlugin.ExcludedDestinationBiomes.Value = Heightmap.Biome.Swamp;
        ProceduralRoadsPlugin.CustomLocations.Value = " ModCamp , ,OtherCamp,ModCamp";
        ProceduralRoadsPlugin.RequiredLocations.Value = " Port ,Port, port,, ";
        ProceduralRoadsPlugin.WeatheredStructures.Value = false;
        Assert.False(RoadRules.Default.StagedGeneration);
        ProceduralRoadsPlugin.StagedGeneration.Value = ProceduralRoadsPlugin.Toggle.On;
        ProceduralRoadsPlugin.StagedFirstLoadRadius.Value = 3500;
        var rules = ProceduralRoadsPlugin.Configured(RoadRules.Default);
        Assert.Equal(LocationNames.Parse("Port,port"), rules.RequiredLocations);
        Assert.Equal(71, rules.IslandRoadPercentage);
        Assert.Equal(600, rules.WorldDestinationBudget);
        Assert.Equal(IslandSelectionMode.LargestFirst, rules.IslandSelection);
        Assert.False(rules.Weathered);
        Assert.True(rules.StagedGeneration);
        Assert.Equal(3500f, rules.StagedFirstLoadRadius);
        Assert.Equal(Heightmap.Biome.Swamp, rules.ExcludedBiomes);
        Assert.False(rules.Allows(Heightmap.Biome.Swamp));
        Assert.True(rules.Allows(Heightmap.Biome.AshLands));
        Assert.True(rules.CustomLocations.Contains("ModCamp") && rules.CustomLocations.Contains("OtherCamp"));
        Assert.Equal(2, rules.CustomLocations.Count);
        Assert.Equal(RoadRules.Default, rules with
        {
            IslandRoadPercentage = RoadRules.Default.IslandRoadPercentage, WorldDestinationBudget = RoadRules.Default.WorldDestinationBudget,
            IslandSelection = RoadRules.Default.IslandSelection,
            ExcludedBiomes = RoadRules.Default.ExcludedBiomes, CustomLocations = RoadRules.Default.CustomLocations,
            RequiredLocations = RoadRules.Default.RequiredLocations, Weathered = RoadRules.Default.Weathered,
            StagedGeneration = RoadRules.Default.StagedGeneration, StagedFirstLoadRadius = RoadRules.Default.StagedFirstLoadRadius,
        });
        // An island alone takes the whole budget it is given.
        Assert.Equal(600, RoadNetworkSelection.Quota(10_000_000, RoadNetworkSelection.Weight(10_000_000), 1,
            rules.WorldDestinationBudget));
    }

    /// <summary>Two lists naming the same locations are the same setting (the record's equality stamps the generation caches),
    /// whatever their order, spacing or repeats.</summary>
    [Fact]
    public void TheNamedLocationsCompareByValue()
    {
        Assert.Equal(LocationNames.Parse("B, A,A"), LocationNames.Parse("A,B"));
        Assert.Equal(RoadRules.Default with { CustomLocations = LocationNames.Parse("A,B") },
            RoadRules.Default with { CustomLocations = LocationNames.Parse(" B ,A") });
        Assert.NotEqual(LocationNames.Parse("A"), LocationNames.Parse("a"));
        Assert.Equal(LocationNames.None, LocationNames.Parse(" , "));
    }

    /// <summary>A run holds the record it started with: an entry changed after reaches the next run's record, never one already
    /// built (the next-generation-only rule; nothing is deferred or applied while a generation runs).</summary>
    [Fact]
    public void AChangedEntryReachesOnlyTheNextRun()
    {
        using var config = new TestConfig();
        ProceduralRoadsPlugin.RequiredLocations.Value = "OldPort";
        var running = RoadRules.FromConfig();
        ProceduralRoadsPlugin.RequiredLocations.Value = "NewPort";
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 5;
        ProceduralRoadsPlugin.CustomLocations.Value = "ModCamp";
        Assert.Equal(RoadRules.Ambient.IslandRoadPercentage, running.IslandRoadPercentage);
        Assert.False(running.CustomLocations.Contains("ModCamp"));
        var next = RoadRules.FromConfig();
        Assert.Equal(LocationNames.Parse("OldPort"), running.RequiredLocations);
        Assert.Equal(LocationNames.Parse("NewPort"), next.RequiredLocations);
        Assert.Equal(5, next.IslandRoadPercentage);
        Assert.True(next.CustomLocations.Contains("ModCamp"));
    }

    /// <summary>The locations the CustomLocations entry names are known before any generation (on a loaded world no generation
    /// runs, and another mod asking for the registered names, or a manual road, must see them as a generation would).</summary>
    [Fact]
    public void ConfiguredLocationsAreKnownBeforeAnyGeneration()
    {
        using var config = new TestConfig();
        Assert.DoesNotContain("ConfiguredCamp", RoadNetworkGenerator.GetRegisteredLocations());
        ProceduralRoadsPlugin.CustomLocations.Value = "ConfiguredCamp";
        Assert.False(RoadLifecycleManager.IsGenerating);
        ProceduralRoadsPlugin.RequiredLocations.Value = "RequiredCamp,ConfiguredCamp";
        var registered = RoadNetworkGenerator.GetRegisteredLocations();
        Assert.Single(registered.Where(n => n == "ConfiguredCamp"));
        Assert.Contains("RequiredCamp", registered);
    }

    /// <summary>A master (1.4.4) player's .cfg loads: its removed entries (RoadWidth, MaxLocationsPerIsland, PathfindingMaxIterations
    /// at master's 10000) stay ignored orphans, so every run searches with <see cref="RoadConstants.PathfindingMaxIterations"/> and
    /// <see cref="RoadRules.WorldDestinationBudget"/> keeps its shipped default, while a kept entry keeps the player's value.</summary>
    [Fact]
    public void AMasterConfigLoadsWithItsRemovedEntriesIgnored()
    {
        string path = Path.Combine(Path.GetTempPath(), "roads-tests-master-" + Guid.NewGuid().ToString("N") + ".cfg");
        ConfigFile.WriteFile(path, "[Locations]\n\nCustomLocations = MasterCamp\n\n[Roads]\n\nRoadWidth = 5\nIslandRoadPercentage = 50\n" +
            "MaxLocationsPerIsland = 12\nPathfindingMaxIterations = 10000\n");
        try
        {
            using var config = new TestConfig(path);
            var rules = RoadRules.FromConfig();
            Assert.Equal(RoadConstants.PathfindingMaxIterations, rules.PathfindingMaxIterations);
            Assert.Equal(50, rules.IslandRoadPercentage);
            Assert.Equal(RoadRules.Default.WorldDestinationBudget, rules.WorldDestinationBudget);
            Assert.True(rules.CustomLocations.Contains("MasterCamp"));
        }
        finally { ConfigFile.WriteFile(path, null); }
    }

    /// <summary>A 1.x player's .cfg loses exactly the three settings 2.0 removed (ProceduralRoadsPlugin.DropRemovedSettings): the
    /// saved file no longer holds them, every other key stays (a kept 1.x value, another mod's unbound key), and a file with
    /// none of them is not saved again.</summary>
    [Fact]
    public void TheRemovedReleasedSettingsAreTakenOutOfTheFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "roads-tests-drop-" + Guid.NewGuid().ToString("N") + ".cfg");
        ConfigFile.WriteFile(path, "[Locations]\n\nCustomLocations = MasterCamp\n\n[Roads]\n\nRoadWidth = 5\nIslandRoadPercentage = 50\n" +
            "MaxLocationsPerIsland = 12\nPathfindingMaxIterations = 10000\nSomethingElse = 7\n");
        try
        {
            using var config = new TestConfig(path);
            Assert.Equal(3, ProceduralRoadsPlugin.DropRemovedSettings(config.File));
            string text = ConfigFile.ReadFile(path)!;
            Assert.DoesNotContain("RoadWidth", text);
            Assert.DoesNotContain("MaxLocationsPerIsland", text);
            Assert.DoesNotContain("PathfindingMaxIterations", text);
            Assert.Contains("SomethingElse = 7", text);
            Assert.Contains("IslandRoadPercentage = 50", text);
            Assert.Contains("CustomLocations = MasterCamp", text);
            int saves = config.File.SaveCount;
            Assert.Equal(0, ProceduralRoadsPlugin.DropRemovedSettings(config.File));
            Assert.Equal(saves, config.File.SaveCount);
            Assert.Equal(50, RoadRules.FromConfig().IslandRoadPercentage);
        }
        finally { ConfigFile.WriteFile(path, null); }
    }

    /// <summary>A .cfg that cannot be read again after it changed (ProceduralRoadsPlugin.ReloadSettings) is said so with why,
    /// not swallowed: the error names the file and carries the exception's message.</summary>
    [Fact]
    public void AReloadThatFailsSaysWhy()
    {
        string path = Path.Combine(Path.GetTempPath(), "roads-tests-reload-" + Guid.NewGuid().ToString("N") + ".cfg");
        var config = new ConfigFile(path, saveOnInit: false);
        var lines = new System.Collections.Generic.List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try { ProceduralRoadsPlugin.ReloadSettings(config); }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
        string error = Assert.Single(lines, l => l.Contains("There was an issue loading your"));
        Assert.Contains(Path.GetFileName(path) + ": Could not find file", error);
    }

    /// <summary>The .cfg is read at a game entry only: RoadRules.FromConfig is called by the seven entries (a world's first
    /// generation, the island scan, road_generate, road_regen_islands, the
    /// three manual road commands), the public name and placement
    /// APIs and the main-thread topology snapshot. The entries' values are read only by
    /// ProceduralRoadsPlugin.Configured. A reader off the main thread, or in the middle of a run, would fail here.</summary>
    [Fact]
    public void TheConfigIsReadOnlyAtTheGameEntries()
    {
        string root = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        var calls = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadAllLines(f).Select(l => (file: Path.GetFileName(f), line: l)))
            .Where(x => x.line.Contains("FromConfig()") && !x.line.TrimStart().StartsWith("//"))
            .GroupBy(x => x.file).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new[] { ("ConsoleCommands.cs", 3), ("ManualRoadCommands.cs", 3), ("PlacedLocations.cs", 1), ("Plugin.cs", 2), ("RoadGenerationProgress.cs", 1), ("RoadNetworkGenerator.cs", 1), ("RoadRules.cs", 1) },
            calls.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, c.Value)).ToArray());

        var valueRead = new Regex(@"\b(IslandRoadPercentage|WorldDestinationBudget|IslandSelectionMode|ExcludedDestinationBiomes|CustomLocations|RequiredLocations|StagedGeneration|StagedFirstLoadRadius)\.Value\b");
        var readers = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllLines(f).Any(l => valueRead.IsMatch(l) && !l.TrimStart().StartsWith("//")))
            .Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "Plugin.Configuration.cs" }, readers);
    }

    /// <summary>Binding <c>[PlayerRoadExtensions]</c> entries leaves <see cref="ProceduralRoadsPlugin.Configured"/>
    /// and all generation settings completely isolated, with player road extensions enabled by default.</summary>
    [Fact]
    public void PlayerRoadExtensionBindingsStayIsolatedFromGenerationConfiguredRules()
    {
        using var genConfig = new TestConfig();
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 65;
        ProceduralRoadsPlugin.WeatheredStructures.Value = false;

        string path = Path.Combine(Path.GetTempPath(), "roads-tests-prext-" + Guid.NewGuid().ToString("N") + ".cfg");
        var extConfig = new ConfigFile(path, saveOnInit: false);
        try
        {
            ProceduralRoadsPlugin.BindPlayerRoadExtensionSettings(extConfig);
            PlayerRoadSettings bound = PlayerRoadSettings.LoadConfig();
            Assert.Equal(PlayerRoadSettings.Default, bound);
            Assert.True(bound.Enabled);
            Assert.False(PlayerRoadSettings.Weathered);
            Assert.Equal(300, bound.PlayerUndoWindowSeconds);
            Assert.Equal(300, ProceduralRoadsPlugin.PlayerRoadUndoWindowSeconds.Value);
            Assert.Equal("T", ProceduralRoadsPlugin.PlayerRoadKeyToggleTether.Value);

            // Toggle PlayerRoadExtensions settings and verify Configured(RoadRules) stays typed and unaffected.
            ProceduralRoadsPlugin.PlayerRoadExtensionsEnabled.Value = false;
            ProceduralRoadsPlugin.PlayerRoadWeathered.Value = true;
            ProceduralRoadsPlugin.PlayerRoadUndoWindowSeconds.Value = 600;
            RoadRules rules = ProceduralRoadsPlugin.Configured(RoadRules.Default);
            Assert.Equal(65, rules.IslandRoadPercentage);
            Assert.False(rules.Weathered);
            PlayerRoadSettings updated = PlayerRoadSettings.LoadConfig();
            Assert.False(updated.Enabled);
            Assert.Equal(600, updated.PlayerUndoWindowSeconds);
            Assert.True(PlayerRoadSettings.Weathered);
        }
        finally
        {
            ProceduralRoadsPlugin.PlayerRoadExtensionsEnabled = null!;
            ProceduralRoadsPlugin.PlayerRoadMaxExtensionLength = null!;
            ProceduralRoadsPlugin.PlayerRoadMaxChainDepthFromGenerated = null!;
            ProceduralRoadsPlugin.PlayerRoadMaxGuideMarks = null!;
            ProceduralRoadsPlugin.PlayerRoadMaxMetersPerPlayer = null!;
            ProceduralRoadsPlugin.PlayerRoadMaxMetersPerIsland = null!;
            ProceduralRoadsPlugin.PlayerRoadCooldownSeconds = null!;
            ProceduralRoadsPlugin.PlayerRoadWeathered = null!;
            ProceduralRoadsPlugin.PlayerRoadRequireCraftingStation = null!;
            ProceduralRoadsPlugin.PlayerRoadCostMultiplier = null!;
            ProceduralRoadsPlugin.PlayerRoadUndoWindowSeconds = null!;
            ProceduralRoadsPlugin.PlayerRoadKeyUndo = null!;
            ProceduralRoadsPlugin.PlayerRoadKeyClear = null!;
            ProceduralRoadsPlugin.PlayerRoadKeyBuild = null!;
            ProceduralRoadsPlugin.PlayerRoadKeyToggleTether = null!;
            PlayerRoadSettings.Reset();
            ConfigFile.WriteFile(path, null);
        }
    }
}
