using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The released build holds nothing only developers read (DevBuild), and the one switch for comparing builds (FixedLocationYaw). The mod's own build checks the assembly itself
/// (ProceduralRoads.csproj, CheckReleasedAssembly); a runner without the game cannot build it, so here the sources are read for
/// the ways it could come back.
/// </summary>
public sealed class ReleasedBuildTests
{
    private static readonly string Mod = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads");

    /// <summary>The mod's sources the released build compiles, by path, their comments left out.</summary>
    private static IEnumerable<(string path, string code)> Released() =>
        Directory.GetFiles(Mod, "*.cs", SearchOption.AllDirectories)
            .Select(file => (path: file.Substring(Mod.Length + 1).Replace('\\', '/'), file))
            .Where(f => !f.path.StartsWith("Src/Debug/", StringComparison.Ordinal) && !f.path.StartsWith("obj/", StringComparison.Ordinal)
                && !f.path.StartsWith("bin/", StringComparison.Ordinal) && f.path != "Src/Utils/DevBuild.cs")
            .Select(f => (f.path, Regex.Replace(File.ReadAllText(f.file), @"//[^\n]*", "")));

    [Fact]
    public void DebugLinesAndSwitchesGoThroughDevBuildOnly()
    {
        var found = Released().SelectMany(f => Regex.Matches(f.code, @"\bLogDebug\b|\bLogLevel\.Debug\b|\bDebugSwitches\b|\bGetEnvironmentVariable\b|\bROADS_DIAGNOSTICS\b")
            .Cast<Match>().Select(m => $"{f.path}: {m.Value}")).ToList();
        // The one switch of the released build, and the one place a switch is read.
        found.Remove("Src/Roads/FixedLocationYaw.cs: DebugSwitches");
        found.RemoveAll(f => f is "Src/Utils/DebugSwitches.cs: DebugSwitches" or "Src/Utils/DebugSwitches.cs: GetEnvironmentVariable");
        Assert.True(found.Count == 0, "through DevBuild, or in Src/Debug: " + string.Join("; ", found));
    }

    [Fact]
    public void TheReleasedBuildReadsTheFixedLocationYawSwitchOffByDefault()
    {
        string code = Released().Single(f => f.path == "Src/Roads/FixedLocationYaw.cs").code;
        Assert.Contains("internal static bool On => s_on ??= DebugSwitches.Flag(Switch, false);", code);
        // Compiled in every build, and the mod's build fails when the released assembly does not read it.
        Assert.DoesNotContain("#if", code);
        Assert.DoesNotContain("#if", Released().Single(f => f.path == "Src/Utils/DebugSwitches.cs").code);
        Assert.Contains($"!uses(\"PROCEDURALROADS_\") || !uses(\"{FixedLocationYaw.Switch}\")", File.ReadAllText(Path.Combine(Mod, "ProceduralRoads.csproj")));
    }

    [Fact]
    public void TheReleasedBuildCompilesNoneOfSrcDebugAndIsChecked()
    {
        string project = File.ReadAllText(Path.Combine(Mod, "ProceduralRoads.csproj")).Replace("\r\n", "\n");
        Assert.Contains("<ItemGroup Condition=\"'$(RoadsDiagnostics)' != 'true'\">\n        <Compile Remove=\"Src/Debug/**/*.cs\" />", project);
        Assert.Contains("<DefineConstants Condition=\"'$(RoadsDiagnostics)' == 'true'\">$(DefineConstants);" + DevBuild.Symbol + "</DefineConstants>", project);
        Assert.Contains("<Target Name=\"CheckReleasedAssembly\" AfterTargets=\"CopyFilesToOutputDirectory\" Condition=\"'$(RoadsDiagnostics)' != 'true'\">", project);
        // Only a Debug build turns it on by itself.
        Assert.Single(Regex.Matches(project, "<RoadsDiagnostics"));
        Assert.Contains("<RoadsDiagnostics Condition=\"'$(RoadsDiagnostics)' == '' and '$(Configuration)' == 'Debug'\">true</RoadsDiagnostics>", project);
    }

    [Fact]
    public void EveryDevBuildCallIsDroppedFromTheReleasedBuild()
    {
        string code = File.ReadAllText(Path.Combine(Mod, "Src", "Utils", "DevBuild.cs")).Replace("\r\n", "\n");
        // A method without [Conditional], or a switch that is no constant there, would leave its work in.
        Assert.DoesNotMatch(new Regex(@"\n    internal static void "), code);
        var off = Regex.Matches(code, @"\n#else\n(.*?)\n#endif", RegexOptions.Singleline).Cast<Match>().SelectMany(m => m.Groups[1].Value.Split('\n')).ToList();
        Assert.True(off.Count >= 5);
        Assert.All(off, line => Assert.StartsWith("    internal const ", line));
    }

    /// <summary>What a dropped call may ask while it says or counts something: each reads, and changes nothing. A name goes in here
    /// only once it is seen to change nothing; work the mod needs is done before the call. The mod's own by their type.</summary>
    private static readonly HashSet<string> OnlyReads = new(StringComparer.Ordinal)
    {
        "is", "var", "when", "and", "or", "not",
        // .NET, Unity, the game
        "Abs", "Clamp", "Contains", "ConvertAll", "Count", "Distance", "GetComponent", "GetLocationList", "GetOwner", "GetPrefab", "GetTimestamp", "GetType",
        "Invariant", "IsNaN", "Join", "List", "Max", "OrderBy", "Select", "Split", "Sqrt", "Sum", "ToString", "TrimEnd", "Union", "Vector2",
        // the mod's own
        "LocationsFirstLoad.Ms", "PlacedLocations.TryGetReady",
        "RoadNetworkGenerator.ArrivalOffset", "RoadNetworkGenerator.Biomes", "RoadNetworkGenerator.LandIn", "RoadNetworkGenerator.RidgeRise",
        "RoadNetworkGenerator.RingOffText", "RoadPathfinder.CellCentre", "RoadPathfinder.PenalizedWaypoints", "RoadRockCarve.PrefabName",
        "RoadRockProbe.Resting", "RoadRockStats.MsText", "RoadStairRuns.Climb", "RoadStairRuns.HighestWalk", "RoadStairRuns.Laid", "RoadStairRuns.Said",
        "RoadStairRuns.SettledHeading", "ServerTerrainBake.BuilderQueue", "ServerTerrainBake.StatusLine", "StairChain.OverADip", "StairEnds.Line",
        "StairLayout.RestFloorsOf", "StairLayout.Wrap", "StructureEnds.MostSteps",
    };

    /// <summary>The outermost type whose code stands at <paramref name="at"/>: a file may hold a part of another's (ManualRoads.cs, of
    /// RoadNetworkGenerator).</summary>
    private static string TypeAt(MatchCollection types, int at) =>
        types.Cast<Match>().LastOrDefault(m => m.Index <= at)?.Groups[1].Value ?? "";

    private static MatchCollection TypesOf(string code)
    {
        // In a namespace with braces its types stand one step in.
        string step = Regex.IsMatch(code, @"(?m)^namespace [\w.]+\s*$") ? "    " : "";
        return Regex.Matches(code, "(?m)^" + step + @"(?:public |internal |static |sealed |abstract |readonly |partial )*(?:class|struct|interface|record(?: struct)?) (\w+)");
    }

    /// <summary>The calls the released build drops: DevBuild's, and every method [Conditional] on its symbol or left without a body, where
    /// its own file calls it.</summary>
    private static IEnumerable<(string at, string type, string call, string arguments)> Dropped()
    {
        var released = Released().Select(f => (f.path, f.code, names: DroppedMethods(f.code))).ToList();
        // Another file's, called by its type: Src/Roads/CrossIslandReads.cs's Skipped is CrossIslandReads.Skipped.
        string others = string.Join("|", released.SelectMany(f => f.names.Select(name => Path.GetFileName(f.path).Split('.')[0] + @"\." + name)));
        foreach (var (path, code, names) in released)
        {
            string calls = @"\bDevBuild\.\w+(?:<\w+>)?\(|\b(?:" + others + @")\(" + (names.Count == 0 ? "" : @"|(?<!\bvoid |\bWalkOn\.)\b(?:" + string.Join("|", names) + @")\(");
            int line = 1, counted = 0;
            MatchCollection types = TypesOf(code);
            foreach (Match m in Regex.Matches(code, calls))
            {
                for (; counted < m.Index; counted++) if (code[counted] == '\n') line++;
                yield return ($"{path}:{line}", TypeAt(types, m.Index), m.Value.TrimEnd('('), CodeOf(code, m.Index + m.Length, ')', out _));
            }
        }
    }

    /// <summary>The methods of a file whose calls the released build drops.</summary>
    private static List<string> DroppedMethods(string code) =>
        Regex.Matches(code, @"\[(?:System\.Diagnostics\.)?Conditional\(DevBuild\.Symbol\)\]\s*[\w ]*?\bvoid (\w+)\(").Cast<Match>()
            .Concat(Regex.Matches(code, @"\bpartial void (\w+)\([^;{]*\);").Cast<Match>()).Select(m => m.Groups[1].Value)
            // The one with a body in every game build (CheckpointStore.World.cs).
            .Where(name => name != "OfLoadedWorld").Distinct().ToList();

    /// <summary>The code from <paramref name="at"/> to its <paramref name="end"/>, without the text of its literals: of an interpolated one, what
    /// stands in its holes.</summary>
    private static string CodeOf(string code, int at, char end, out int ended)
    {
        var said = new System.Text.StringBuilder();
        int deep = 0;
        for (int i = at; i < code.Length; i++)
        {
            char c = code[i];
            if (deep == 0 && c == end) { ended = i; return said.ToString(); }
            if (c is '(' or '[' or '{') deep++;
            else if (c is ')' or ']' or '}') deep--;
            if (c == '\'')
            {
                for (i++; code[i] != '\''; i++) if (code[i] == '\\') i++;
                continue;
            }
            if (c != '"' && !(c is '$' or '@' && code[i + 1] is '"' or '$' or '@')) { said.Append(c); continue; }
            bool holes = false, verbatim = false;
            for (; code[i] != '"'; i++) { holes |= code[i] == '$'; verbatim |= code[i] == '@'; }
            for (i++; code[i] != '"' || verbatim && code[i + 1] == '"'; i++)
            {
                if (code[i] == '\\' && !verbatim || code[i] == '"' || holes && code[i] is '{' or '}' && code[i + 1] == code[i]) i++;
                else if (holes && code[i] == '{') said.Append('(').Append(CodeOf(code, i + 1, '}', out i)).Append(')');
            }
        }
        throw new InvalidDataException("no end");
    }

    /// <summary>Why <paramref name="arguments"/> would take something with them, or null.</summary>
    private static string? Changes(string type, string arguments)
    {
        if (Regex.IsMatch(arguments, @"\+\+|--")) return "counts on";
        if (Regex.IsMatch(arguments, @"(?<![=!<>])=(?![=>])")) return "assigns";
        if (Regex.IsMatch(arguments, @"\bout\s+(?!_\b|var\b|[\w.<>?]+\s+\w)")) return "sets what it is handed";
        foreach (Match m in Regex.Matches(arguments, @"(?:\b(\w+)\.)?\b(\w+)\s*(?:<[\w., ?]+>)?\("))
        {
            // Its type as it is written; an own method of the calling file's type; else a name alone (.NET's, Unity's, the game's).
            string on = m.Groups[1].Value, name = m.Groups[2].Value;
            if (!OnlyReads.Contains(name) && !OnlyReads.Contains((on.Length > 0 && char.IsUpper(on[0]) ? on : type) + "." + name)
                && !(on.Length > 0 && char.IsLower(on[0]) && OnlyReads.Any(own => own.EndsWith("." + name, StringComparison.Ordinal)))) return "calls " + m.Value.TrimEnd('(');
        }
        return null;
    }

    [Fact]
    public void ADroppedCallTakesNothingTheModNeedsWithIt()
    {
        var dropped = Dropped().ToList();
        Assert.True(dropped.Count > 600, $"{dropped.Count} calls found");
        var found = dropped.Select(d => (d.at, d.call, why: Changes(d.type, d.arguments))).Where(d => d.why != null).Select(d => $"{d.at} {d.call} {d.why}").ToList();
        Assert.True(found.Count == 0, "the released build drops the call with its arguments; do the work before it: " + string.Join("; ", found));
    }

    /// <summary>The tallies and notes the mod reads outside a dropped call, every one for a line of a developer's or to put it back as it
    /// was: in the released build each stays as it was reset, so nothing may be decided from one.</summary>
    private static readonly HashSet<string> ReadForALine = new(StringComparer.Ordinal)
    {
        "RoadNetworkGenerator.s_earthworkCalls", "RoadNetworkGenerator.s_earthworkKnown", "RoadNetworkGenerator.s_earthworkReads",
        "RoadRockProbe.LastSaid", "RoadRockStats.Skipped", "RoadStairRuns.m_found", "StairLayout.SearchCause", "StairLayout.SearchTier", "StairLayout.SupportRefusals", "StairLayout.t_ridgeRows", "StairLayout.t_rows",
        "StairLayout.t_rows180", "StairLayout.t_searchMod", "StairLayout.t_searchedAgain", "StairLayout.t_skipped", "StairLayout.t_trenchRefused",
        "StairLayout.t_trenchRows", "StructureEnds.t_fixedRefused", "StructureEnds.t_landsDeepest", "StructureEnds.t_landsPastCap",
        "StructureEnds.t_landsRefused", "StructureEnds.t_waysLanded", "StructureEnds.t_waysOffered", "StructureEnds.t_waysReached",
        "StructureEnds.t_waysUnderFloor",
    };

    [Fact]
    public void WhatADroppedCallKeepsDecidesNothing()
    {
        var kept = new HashSet<(string type, string name)>();
        var left = new List<(string path, string code, MatchCollection types)>();
        foreach (var (path, code) in Released())
        {
            var rest = new System.Text.StringBuilder();
            MatchCollection types = TypesOf(code);
            int from = 0;
            foreach (Match m in Regex.Matches(code, @"\bDevBuild\.(Count|Add|AddTime|Note|Lap|Tally|Say)(?:<\w+>)?\("))
            {
                if (m.Index < from) continue;
                string arguments = CodeOf(code, m.Index + m.Length, ')', out int end);
                rest.Append(code, from, m.Index - from);
                from = end + 1;
                if (m.Groups[1].Value == "Say") continue;
                // A field by its prefix, or another type's by its name.
                foreach (Match t in Regex.Matches(arguments, @"(?:\bref |^)(?:(?:\w+\.)*(\w+)\.)?(\w+)(?=\s*(?:[,:\[]|$))"))
                    if (t.Groups[1].Success || Regex.IsMatch(t.Groups[2].Value, "^[mst]_"))
                        kept.Add((t.Groups[1].Success ? t.Groups[1].Value : TypeAt(types, m.Index), t.Groups[2].Value));
            }
            string without = rest.Append(code, from, code.Length - from).ToString();
            left.Add((path, without, TypesOf(without)));
        }
        Assert.True(kept.Count > 150, $"{kept.Count} tallies found");
        // Each read, and each property that hands one on, whose reads are found in the next round.
        var read = new List<string>();
        for (var found = kept.ToList(); found.Count > 0;)
        {
            var asked = new HashSet<(string type, string name)>(found);
            found.Clear();
            foreach (var (path, code, types) in left)
                // Not where it is declared, set or reset.
                foreach (Match m in Regex.Matches(code, @"(?<![\w.])(?:([A-Z]\w*)\.)?(\w+)\b(?!\s*(?:\[\w+\]\s*)?=(?![=>]))(?!\.Clear\()"))
                {
                    if (!asked.Any(a => a.name == m.Groups[2].Value)) continue;
                    var name = (type: m.Groups[1].Success ? m.Groups[1].Value : TypeAt(types, m.Index), name: m.Groups[2].Value);
                    if (!asked.Contains(name) || ReadForALine.Contains($"{name.type}.{name.name}")) continue;
                    int start = code.LastIndexOf('\n', m.Index) + 1;
                    string before = code.Substring(start, m.Index - start);
                    if (Regex.Match(before, @"\bstatic\b[^=]*?\b(\w+) (?:=>|\{ get)") is { Success: true } property)
                    {
                        var hands = (type: TypeAt(types, m.Index), name: property.Groups[1].Value);
                        if (kept.Add(hands)) found.Add(hands);
                    }
                    // A declaration, the first word of a statement on its own line, or a reset whose answer nobody takes.
                    else if (!Regex.IsMatch(code.Substring(Math.Max(0, m.Index - 400), Math.Min(400, m.Index)), @"\bstatic\b (?:\([^()]*\)\?? )?[^=({;]*\z|(?:[;{})]|\belse)\s*\n\s*(?:(?:System\.Threading\.)?Interlocked\.Exchange\(ref )?\z|\bArray\.Clear\(\z"))
                        read.Add($"{path}: {name.type}.{name.name} after \"{before.Trim()}\"");
                }
        }
        Assert.True(read.Count == 0, "the released build never writes them: " + string.Join("; ", read));
    }

    [Theory]
    [InlineData("GenerationTables.End()", true)]
    [InlineData("$\"{n} kept\"", false)]
    [InlineData("$\"{n++} kept\"", true)]
    [InlineData("$\"{(left = 0)} left; a = b, x++\"", true)]
    [InlineData("$\"a = b, x++ {n:+0.0;-0.0} {{End()}}\"", false)]
    [InlineData("\"a \\\" End() \" + n", false)]
    [InlineData("$\"{string.Join(\", \", Take())}\"", true)]
    [InlineData("Read(out n)", true)]
    [InlineData("Laid(plan)", false)]
    [InlineData("RoadStairRuns.Laid(plan)", false)]
    [InlineData("EntranceArrivals.Laid(placed, arrival)", true)]
    public void WhatAnArgumentChangesIsSeen(string arguments, bool changes) =>
        Assert.Equal(changes, Changes("RoadStairRuns", CodeOf(arguments + ")", 0, ')', out _)) != null);

    /// <summary><paramref name="body"/> without the statements that stand behind an if on DevBuild: the released build has none of them.</summary>
    private static string WithoutDevBuilds(string body)
    {
        for (int from = 0; ;)
        {
            Match m = new Regex(@"\bif \(").Match(body, from);
            if (!m.Success) return body;
            from = m.Index + m.Length;
            if (!CodeOf(body, from, ')', out int end).Contains("DevBuild.")) continue;
            int start = end + 1;
            while (char.IsWhiteSpace(body[start])) start++;
            if (body[start] == '{') CodeOf(body, start + 1, '}', out end); else CodeOf(body, start, ';', out end);
            body = body.Substring(0, m.Index) + body.Substring(end + 1);
            from = m.Index;
        }
    }

    [Theory]
    [InlineData("{ if (DevBuild.Built) log.LogWarning(\"a\"); }", false)]
    [InlineData("{ if (Known(name) && DevBuild.Built) { log.LogWarning(\"a\"); } }", false)]
    [InlineData("{ if (DevBuild.Built) Say(\"b\"); log.LogWarning(\"a\"); }", true)]
    [InlineData("{ if (Known(name)) log.LogWarning(\"a\"); }", true)]
    public void AWarningBehindDevBuildIsNone(string body, bool warns) => Assert.Equal(warns, WithoutDevBuilds(body).Contains("LogWarning"));

    /// <summary>An error the mod goes on from is a warning, not a developer's line alone, where something is missing for it.</summary>
    [Fact]
    public void AnErrorPassedOverIsNotADevelopersAlone()
    {
        var quiet = new List<string>();
        foreach (var (path, code) in Released())
            foreach (Match m in Regex.Matches(code, @"\bcatch\b[^{]*\{"))
            {
                int deep = 1, end = m.Index + m.Length;
                for (; deep > 0; end++) deep += code[end] == '{' ? 1 : code[end] == '}' ? -1 : 0;
                string body = code.Substring(m.Index, end - m.Index);
                if (body.Contains("DevBuild.") && !Regex.IsMatch(WithoutDevBuilds(body), @"\bLogWarning\b|\bLogError\b|\bWarnUnread\b|\bthrow\b")) quiet.Add(path);
            }
        // Each is done again by what comes after it, which says what fails: a prefab not loaded ahead, a save's records not written ahead.
        Assert.Equal(new[] { "Src/Roads/LocationPrefabLevelling.cs", "Src/Roads/RoadNetworkPersistence.cs" }, quiet.OrderBy(p => p, StringComparer.Ordinal));
    }

    /// <summary>The tests the suite leaves out on the mod as it is released (released-build.runsettings) are tests there are.</summary>
    [Fact]
    public void TheTestsLeftOutOfTheReleasedBuildsSuiteExist()
    {
        string settings = File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads.Tests", "released-build.runsettings"));
        var names = Regex.Matches(settings, @"FullyQualifiedName!=([\w.]+)\.(\w+)").Cast<Match>().ToList();
        Assert.NotEmpty(names);
        Assert.All(names, n => Assert.True(typeof(ReleasedBuildTests).Assembly.GetType(n.Groups[1].Value)?.GetMethod(n.Groups[2].Value) != null, n.Value));
    }
}
