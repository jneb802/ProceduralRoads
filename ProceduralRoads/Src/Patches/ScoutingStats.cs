using System.Globalization;
using System.Text;

namespace ProceduralRoads;

/// <summary>What this player's own road searches do and did, in the strip under the game's F2 panel (ConnectPanel_Patch), beneath how far the network is
/// (RoadGenerationStatus): its words. No engine types, so the unit tests compile this file.</summary>
internal static class ScoutingStats
{
    /// <summary>The lines, none where nothing is searched or told: this machine's searches and threads, what each way at work does, and
    /// how the last search ended.</summary>
    internal static string Text(PlayerRoadSearches searches, (int Searching, int Allowed) player)
    {
        var text = new StringBuilder();
        void Line(string line) { if (text.Length > 0) text.Append('\n'); text.Append(line); }
        if (searches.Ways.Count > 0) Line($"Scouting a road on {Number(player.Searching)} of {Count(player.Allowed, "thread", "threads")}");
        foreach (PlayerRoadSearches.Working way in searches.Ways)
            Line($"  {Name(way.Line)}{(way.Closer ? Closer : "")}: {Doing(way.Step)}, {Count(way.Steps, "step", "steps")}, {Seconds(way.Seconds)}{(way.Left ? " (to where you aimed before)" : "")}");
        if (searches.Last is { } last)
            Line(last.Road
                ? $"Last search: a road of {last.Metres.ToString("F0", CultureInfo.InvariantCulture)} m in {Seconds(last.Seconds)}. {Name(last.Line)}{(last.Closer ? Closer : "")}."
                : $"Last search: no road in {Seconds(last.Seconds)}. {last.Why}");
        return text.ToString();
    }

    /// <summary>Said after a way's name where it searches on the finer grid (PlayerRoadClientPlanner.CloserCell).</summary>
    private const string Closer = ", a closer look";

    /// <summary>A way of the search in the player's words.</summary>
    internal static string Name(PlayerRoadClientPlanner.SearchLine line) => line switch
    {
        PlayerRoadClientPlanner.SearchLine.Onward => "On from the road shown before",
        PlayerRoadClientPlanner.SearchLine.Quick => "Quick look",
        PlayerRoadClientPlanner.SearchLine.QuickStairs => "Quick look, on stairs",
        PlayerRoadClientPlanner.SearchLine.QuickPlain => "Quick look, without stairs",
        PlayerRoadClientPlanner.SearchLine.Full => "Thorough look",
        PlayerRoadClientPlanner.SearchLine.OtherWay => "From the far end",
        PlayerRoadClientPlanner.SearchLine.Generated => "As the world's own roads",
        PlayerRoadClientPlanner.SearchLine.OnStairs => "On stairs",
        PlayerRoadClientPlanner.SearchLine.NoStairs => "Without stairs",
        PlayerRoadClientPlanner.SearchLine.OtherNoStairs => "From the far end, without stairs",
        PlayerRoadClientPlanner.SearchLine.NoBridges => "Without stairs or bridges",
        _ => line.ToString(),
    };

    internal static string Doing(PlayerRoadStep step) => step switch
    {
        PlayerRoadStep.Path => "looking for a way",
        PlayerRoadStep.Crossing => "trying a crossing",
        PlayerRoadStep.Staircase => "laying a staircase",
        PlayerRoadStep.Check => "checking the road",
        _ => "waiting",
    };

    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    private static string Count(long n, string one, string many) => $"{Number(n)} {(n == 1 ? one : many)}";
    private static string Seconds(double s) => s < 60d ? $"{s.ToString(s < 10d ? "F1" : "F0", CultureInfo.InvariantCulture)} s" : RoadGenerationPanel.Duration(s);
}
