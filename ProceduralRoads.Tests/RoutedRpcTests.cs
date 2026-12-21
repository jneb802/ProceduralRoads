using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Every routed RPC the mod sends has a handler: one the mod registers, or one of the game's own. A send no one registers
/// is a message to nowhere on every call (the template's "RequestAdminSync" went to the server on every join).
/// </summary>
public sealed class RoutedRpcTests
{
    /// <summary>The game's own routed RPCs the mod sends.</summary>
    private static readonly HashSet<string> Vanilla = new() { "\"ShowMessage\"" };

    // Comments blanked, strings kept: the RPC names are string literals.
    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*|@""(?:[^""]|"""")*""|""(?:[^""\\\n]|\\.)*""|'(?:[^'\\\n]|\\.)*'",
        RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Sent = new(@"InvokeRoutedRPC\(\s*[^,()]*(?:\([^()]*\))?\s*,\s*([^,()]+?)\s*[,)]", RegexOptions.Compiled);
    private static readonly Regex Registered = new(@"\.Register(?:<[^>]*>)?\(\s*([^,()]+?)\s*,", RegexOptions.Compiled);

    private static IEnumerable<string> ModSources()
    {
        string mod = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads");
        string sep = Path.DirectorySeparatorChar.ToString();
        return Directory.GetFiles(mod, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(sep + "obj" + sep) && !f.Contains(sep + "bin" + sep))
            .Select(f => Comments.Replace(File.ReadAllText(f), m => m.Value.StartsWith("/") ? new string('\n', m.Value.Count(c => c == '\n')) : m.Value));
    }

    [Fact]
    public void EveryRoutedRpcSentHasAHandler()
    {
        var sources = ModSources().ToList();
        var registered = new HashSet<string>(sources.SelectMany(s => Registered.Matches(s).Cast<Match>().Select(m => m.Groups[1].Value)));
        var sent = sources.SelectMany(s => Sent.Matches(s).Cast<Match>().Select(m => m.Groups[1].Value)).ToList();
        Assert.NotEmpty(sent);
        var unhandled = sent.Where(name => !Vanilla.Contains(name) && !registered.Contains(name)).Distinct().ToList();
        Assert.True(unhandled.Count == 0, "Routed RPCs sent that nothing registers: " + string.Join(", ", unhandled));
    }
}
