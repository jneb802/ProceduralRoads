using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The suite's hooks are compiled into the suite only: every member named "...ForTests", and the oracles a test switches the
/// rule back to (StructureEnds' landing oracles, StairKeepOut's uncached parts), and the hooks a test sets to run or fault
/// at a point of the work (generation's road storage hooks, the publication and append hooks, the staircase judges', the Location rule exceptions a test adds), is
/// declared inside <c>#if ROADS_TESTS</c>.
/// The game's build may keep an oracle's name as a fixed <c>=&gt; false</c> getter in the <c>#else</c>, which nothing can set.
/// </summary>
public sealed class ShippingTestHookTests
{
    private static readonly Regex Declaration = new(
        @"^\s*(?:\[[^\]]*\]\s*)*(?:internal|public|private|protected)\b[^=;(]*?\b(\w+ForTests|LandsOverWaterAlways|LandsEveryWay|WholeCapInOrder|ForUncachedParts|BeforeRoadStorage|WhileStoringRoad|AfterStoringRoad|RefusedFirst|AfterEarthworkPenalty|RoadChecked|t_meetingsAsked|BeforeWorkerCompletionCheck|BeforeAppendTransaction|AfterAppendPublication|BeforeStatisticsPublication|BeforeVersionCalculation|EndsJudged|BeforeTopFinish|TestExceptions)\b\s*(?:\{|=>|\(|;|=)",
        RegexOptions.Compiled);
    private static readonly Regex FixedFalse = new(@"=>\s*false\s*;\s*$", RegexOptions.Compiled);

    [Fact]
    public void TestHooksAreCompiledIntoTheSuiteOnly()
    {
        string src = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        var outside = new List<string>();
        foreach (string file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            // One entry per open #if: whether the branch the line is in compiles only into the suite.
            var tests = new Stack<bool>();
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("#if")) { tests.Push(Regex.IsMatch(line, @"^#if\s+ROADS_TESTS\s*$")); continue; }
                if (line.StartsWith("#elif") || line.StartsWith("#else")) { if (tests.Count > 0) { tests.Pop(); tests.Push(false); } continue; }
                if (line.StartsWith("#endif")) { if (tests.Count > 0) tests.Pop(); continue; }
                if (line.StartsWith("//")) continue;
                Match m = Declaration.Match(lines[i]);
                if (!m.Success || tests.Contains(true) || FixedFalse.IsMatch(lines[i])) continue;
                outside.Add($"{file.Substring(src.Length)}:{i + 1}: {m.Groups[1].Value}");
            }
        }
        Assert.True(outside.Count == 0, "Test hooks compiled into the game's build (wrap them in #if ROADS_TESTS):\n" + string.Join("\n", outside));
    }
}
