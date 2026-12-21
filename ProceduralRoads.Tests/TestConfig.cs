using System;
using System.IO;
using BepInEx.Configuration;

namespace ProceduralRoads.Tests;

/// <summary>The plugin's generation entries bound on a config file in memory, as Awake binds them on the .cfg
/// (ProceduralRoadsPlugin.BindGenerationSettings), for a test that starts a run through a game entry (RoadRules.FromConfig);
/// unbound again on dispose, so the rest of the suite's entries read the record they are given.</summary>
internal sealed class TestConfig : IDisposable
{
    internal readonly ConfigFile File;

    internal TestConfig(string? path = null)
    {
        File = new ConfigFile(path ?? Path.Combine(Path.GetTempPath(), "roads-tests-" + Guid.NewGuid().ToString("N") + ".cfg"), false)
            { SaveOnConfigSet = false };
        ProceduralRoadsPlugin.BindGenerationSettings(File);
    }

    public void Dispose()
    {
        ProceduralRoadsPlugin.IslandRoadPercentage = null!;
        ProceduralRoadsPlugin.WorldDestinationBudget = null!;
        ProceduralRoadsPlugin.IslandSelectionMode = null!;
        ProceduralRoadsPlugin.ExcludedDestinationBiomes = null!;
        ProceduralRoadsPlugin.CustomLocations = null!;
        ProceduralRoadsPlugin.RequiredLocations = null!;
        ProceduralRoadsPlugin.WeatheredStructures = null!;
        ProceduralRoadsPlugin.StagedGeneration = null!;
        ProceduralRoadsPlugin.StagedFirstLoadRadius = null!;
        ProceduralRoadsPlugin.BridgeJobs = null!;
        ProceduralRoadsPlugin.BridgeJobsTargetShare = null!;
        ProceduralRoadsPlugin.BridgeJobsMaxPerIsland = null!;
        ProceduralRoadsPlugin.BridgeJobsMinSpacingMeters = null!;
        ProceduralRoadsPlugin.BridgeJobsMinSpanMeters = null!;
        ProceduralRoadsPlugin.BridgeJobsMaxSpanMeters = null!;
        ProceduralRoadsPlugin.BridgeJobsStarterIslandCap = null!;
        ProceduralRoadsPlugin.BridgeJobsLeaveAbutments = null!;
        ProceduralRoadsPlugin.BridgeJobsAllowViaducts = null!;
        ProceduralRoadsPlugin.BridgeJobsIncludeShallowPools = null!;
        ProceduralRoadsPlugin.BridgeJobsRuinTier = null!;
        ProceduralRoadsPlugin.BridgeJobsCutPortLinks = null!;
        ProceduralRoadsPlugin.BridgeJobsAutoComplete = null!;
    }
}
