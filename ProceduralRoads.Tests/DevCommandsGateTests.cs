using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The developer commands' one switch (PROCEDURALROADS_DEV_COMMANDS, DevBuild.Commands), which only a developer's build has.
/// The console layer is not built offline (it needs the game's UI), so its source is read: road_generate and road_regen_islands
/// read their words with that switch and nothing else, the switch is off unless set, and off the word replaceall is refused
/// (ExistingWorldFirstLoad.ReadCommand, run here). The developer commands are registered only with it, and the bridge gallery
/// (road_bridge_gallery) shapes its ground and places its pieces through the network's own owners.
/// </summary>
public sealed class DevCommandsGateTests
{
    private static string Source(string folder = "Utils", string file = "ConsoleCommands.cs") =>
        File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", folder, file)).Replace("\r\n", "\n");

    [Fact]
    public void RoadGenerateAndRoadRegenIslandsRefuseReplaceAllWithoutTheSwitch()
    {
        string code = Source();
        Assert.Matches(new Regex(@"internal static readonly bool Commands = DebugSwitches\.Flag\(""DEV_COMMANDS"", false\);"), Source("Utils", "DevBuild.cs"));
        Assert.False(DebugSwitches.Flag("DEV_COMMANDS", false));
        // Every read of the commands' words is told the switch, in both commands and nowhere a constant.
        var reads = Regex.Matches(code, @"ExistingWorldFirstLoad\.ReadCommand\(args\.Args\.Skip\(1\)\.ToArray\(\), ([\w.]+),").Cast<Match>().ToList();
        Assert.Equal(2, reads.Count);
        Assert.All(reads, m => Assert.Equal("DevBuild.Commands", m.Groups[1].Value));
        foreach (string command in new[] { "GenerateRoadsCommand", "RegenerateIslandHere" })
        {
            int at = code.IndexOf($"private static void {command}(", System.StringComparison.Ordinal);
            Assert.True(at >= 0, command);
            int next = code.IndexOf("private static void ", at + 1, System.StringComparison.Ordinal);
            if (next < 0) next = code.Length;
            Assert.Contains("ReadCommand(args.Args.Skip(1).ToArray(), DevBuild.Commands,", code.Substring(at, next - at));
        }
        foreach (string[] words in new[] { new[] { "replaceall" }, new[] { "100", "200", "replaceall" } })
        {
            Assert.Equal("unknown word 'replaceall'", ExistingWorldFirstLoad.ReadCommand(words, developer: false, out _, out _, out bool replaceAll, out _));
            Assert.False(replaceAll);
        }
    }

    [Fact]
    public void TheDeveloperCommandsAreRegisteredOnlyWithTheSwitch()
    {
        string devReg = Source("Debug", "DevBuild.Commands.cs");
        Assert.Contains("static partial void RegisterThem()\n    {\n        if (!Commands) return;\n        ConsoleCommands.RegisterDevCommands();", devReg);
        Assert.Contains("BridgeKitCommands.Register();", devReg);
        string dev = Source("Debug", "ConsoleCommands.Debug.cs"), players = Source();
        Assert.DoesNotContain("BridgeKitCommands.Register()", players);
        foreach (string name in new[] { "road_debug", "road_owner", "road_bake", "road_zone_report", "road_crossings", "road_bridges", "road_bridge_repairs", "road_location", "road_ends" })
        {
            string registered = $"\"{name}\",";
            Assert.Single(Regex.Matches(dev, Regex.Escape(registered)));
            Assert.DoesNotContain(registered, players);
        }
        string bridgeDev = Source("Debug", "BridgeKitCommands.cs");
        foreach (string name in new[] { "road_bridge_kits", "road_bridge_validate", "road_bridge_preview", "road_bridge_gallery" })
        {
            string registered = $"\"{name}\",";
            Assert.Single(Regex.Matches(bridgeDev, Regex.Escape(registered)));
            Assert.DoesNotContain(registered, players);
        }
    }

    [Fact]
    public void TheBridgeGalleryShapesItsGroundAsAManualRoadAndPlacesByThePlacingPath()
    {
        string gallery = Source("Debug", "BridgeKitGallery.Debug.cs");
        // Its lanes' ground as one manual road's append (the terrain writer, the road clearing, saved with the network), as the
        // staircase gallery levels its pad; its pieces by the one placing path; each kit solved on the finished ground.
        Assert.Contains("RoadNetworkGenerator.AppendManualRoad(", gallery);
        Assert.Contains("StructurePlacement.SpawnLoose(", gallery);
        Assert.Contains("StructureGround.Vertices(", gallery);
        foreach (string own in new[] { "m_levelDelta", "m_paintMask", "GetAndCreateTerrainCompiler", ".Regenerate()", "Instantiate(" })
            Assert.DoesNotContain(own, gallery);
        // It registers no kit itself: with the built-in kits off, the network's own crossings never get one.
        Assert.DoesNotContain("RegisterAll(", gallery);
    }
}
