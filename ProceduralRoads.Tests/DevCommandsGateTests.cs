using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The developer commands' one switch (PROCEDURALROADS_DEV_COMMANDS, ConsoleCommands.DevCommands). The console layer is not
/// built offline (it needs the game's UI), so its source is read: road_generate and road_regen_islands read their words with
/// that switch and nothing else, the switch is off unless set, and off the word replaceall is refused (ExistingWorldFirstLoad.
/// ReadCommand, run here). The road point commands are registered only with it.
/// </summary>
public sealed class DevCommandsGateTests
{
    private static string Source() =>
        File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Utils", "ConsoleCommands.cs")).Replace("\r\n", "\n");

    [Fact]
    public void RoadGenerateAndRoadRegenIslandsRefuseReplaceAllWithoutTheSwitch()
    {
        string code = Source();
        Assert.Matches(new Regex(@"internal static readonly bool DevCommands = DebugSwitches\.Flag\(""DEV_COMMANDS"", false\);"), code);
        Assert.False(DebugSwitches.Flag("DEV_COMMANDS", false));
        // Every read of the commands' words is told the switch, in both commands and nowhere a constant.
        var reads = Regex.Matches(code, @"ExistingWorldFirstLoad\.ReadCommand\(args\.Args\.Skip\(1\)\.ToArray\(\), (\w+),").Cast<Match>().ToList();
        Assert.Equal(2, reads.Count);
        Assert.All(reads, m => Assert.Equal("DevCommands", m.Groups[1].Value));
        foreach (string command in new[] { "GenerateRoadsCommand", "RegenerateIslandHere" })
        {
            int at = code.IndexOf($"private static void {command}(", System.StringComparison.Ordinal);
            Assert.True(at >= 0, command);
            int next = code.IndexOf("private static void ", at + 1, System.StringComparison.Ordinal);
            Assert.Contains("ReadCommand(args.Args.Skip(1).ToArray(), DevCommands,", code.Substring(at, next - at));
        }
        foreach (string[] words in new[] { new[] { "replaceall" }, new[] { "100", "200", "replaceall" } })
        {
            Assert.Equal("unknown word 'replaceall'", ExistingWorldFirstLoad.ReadCommand(words, developer: false, out _, out _, out bool replaceAll, out _));
            Assert.False(replaceAll);
        }
    }

    [Fact]
    public void TheRoadPointCommandsAreRegisteredOnlyWithTheSwitch()
    {
        string code = Source();
        int dev = code.IndexOf("private static void RegisterDevCommands()", System.StringComparison.Ordinal);
        Assert.True(dev >= 0);
        int end = code.IndexOf("\n    }\n", dev, System.StringComparison.Ordinal);
        string devBody = code.Substring(dev, end - dev);
        foreach (string name in new[] { "road_debug", "road_debug_markers", "road_debug_markers_clear", "road_debug_log" })
        {
            string registered = $"\"{name}\",";
            Assert.Contains(registered, devBody);
            Assert.Single(Regex.Matches(code, Regex.Escape(registered)));
        }
        Assert.Contains("if (DevCommands)\n        {\n            RegisterDevCommands();", code);
        Assert.DoesNotContain("road_terrain_compare", code);
        Assert.DoesNotContain("road_biome_check", code);
    }
}
