using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ProceduralRoads;

/// <summary>The panel's pure layout rules. No engine types, so the unit tests compile this file.</summary>
internal static partial class RoadGenerationPanel
{
    internal const int Columns = 2;

    /// <summary>Islands alternate between the two columns: slot 0 left, 1 right, 2 left, and so on. One island
    /// left is the same layout with an empty right column.</summary>
    internal static (int Column, int Row) Cell(int index) => (index % Columns, index / Columns);

    /// <summary>Smallest text size a row is shrunk to before islands are summarised instead.</summary>
    internal const float MinFontSize = 9f;

    /// <summary>Text size and row height for a viewport and an island count. Rows get the natural size (set by the
    /// viewport height) and, when the rows needed would not fit, shrink together (text and padding) until they do.
    /// If even <see cref="MinFontSize"/> rows would not fit, only the rows that do fit are laid out and the last cell
    /// is given to a "+N more islands" line. Shown is the number of cells used (islands, plus the summary cell when
    /// there is one); Hidden is the number of islands behind the summary line, zero when everything fits.</summary>
    internal static (float FontSize, float RowHeight, int Shown, int Hidden) Metrics(float viewportHeight, int islands)
    {
        float font = System.Math.Max(12f, System.Math.Min(20f, viewportHeight / 30f));
        float perFont = (font * 3.6f + 14f) / font;
        int lines = System.Math.Max(1, (islands + Columns - 1) / Columns);
        float rowHeight = font * perFont;
        if (lines * rowHeight > viewportHeight)
        {
            font = System.Math.Max(MinFontSize, font * viewportHeight / (lines * rowHeight));
            rowHeight = font * perFont;
        }
        if (lines * rowHeight <= viewportHeight + .01f) return (font, rowHeight, islands, 0);
        int cells = System.Math.Max(1, (int)(viewportHeight / rowHeight)) * Columns;
        return (font, rowHeight, cells, islands - cells + 1);
    }

    /// <summary>What the island is doing, in words. The internal stage names stay (tests and the adapter read them);
    /// only the display changes: Pricing is "Planning routes", Connecting is "Building roads", Fitting is "Fitting terrain".</summary>
    internal static string StageLabel(RoadIslandProgress row) => row.Stage switch
    {
        "Pricing" => $"Planning routes {row.PricesCompleted}/{row.PricesTotal}",
        "Connecting" => "Building roads",
        "Fitting" => "Fitting terrain",
        "Preparing" => "Preparing",
        _ => row.Stage,
    };

    private static readonly string[] BiomePrefixes =
        { "Meadows_", "BlackForest_", "Swamp_", "Mountain_", "Plains_", "Mistlands_", "Ashlands_", "DeepNorth_", "Ocean_" };

    /// <summary>A prefab name made readable: a leading biome prefix goes, other underscores become spaces and camel
    /// case is split ("Mistlands_DvergrBossEntrance1" becomes "Dvergr Boss Entrance1", "Hildir_cave" "Hildir cave",
    /// "Mistlands_GuardTower3_ruined_new" "Guard Tower3 ruined new"; "Crypt4" stays).</summary>
    internal static string FriendlyName(string prefab)
    {
        string name = prefab;
        foreach (string prefix in BiomePrefixes)
            if (name.Length > prefix.Length && name.StartsWith(prefix, System.StringComparison.Ordinal)) { name = name.Substring(prefix.Length); break; }
        var text = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] == '_') { text.Append(' '); continue; }
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) text.Append(' ');
            text.Append(name[i]);
        }
        return text.ToString();
    }

    internal static string Duration(double seconds)
    {
        int total = (int)seconds;
        return total >= 60 ? $"{total / 60}m {total % 60:00}s" : $"{total}s";
    }

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>Fraction of the island's chosen locations settled, for the progress bar. The total is the chosen locations,
    /// fixed when the island is claimed; replacement destinations (drawn for chosen ones left unreached) are not added to it,
    /// and a settled location stays settled, so the fraction never goes back.</summary>
    internal static float Fraction(RoadIslandProgress row) =>
        row.Destinations <= 0 ? 0f : System.Math.Min(1f, row.Processed / (float)row.Destinations);

    /// <summary>The starting area's colour (the starter islands highlighted in a theme tied to Play now enabling):
    /// the "Starting area" tag on the islands the panel shows while they are built, the "Starting area ready" summary, and Play
    /// now's ready fill (<see cref="PlayReadyFill"/>, the same gold, deeper so its white label reads).</summary>
    internal const string StartingGold = "#ebc76e";
    /// <summary>Play now's fill once it can be pressed (RGBA), the starting area's theme (<see cref="StartingGold"/>).</summary>
    internal static readonly (float R, float G, float B, float A) PlayReadyFill = (.67f, .55f, .20f, 1f);

    /// <summary>Whether the panel shows Play now: only for a hosted staged first load (<see cref="RoadPlayNow"/>).</summary>
    internal static bool PlayShown(RoadGenerationProgress progress) => progress.PlayNow != RoadPlayNow.None;
    /// <summary>Whether Play now can be pressed: the starting area is ready and the host waits (phase "Waiting").</summary>
    internal static bool PlayEnabled(RoadGenerationProgress progress) => progress.PlayNow == RoadPlayNow.Ready && progress.Phase == "Waiting";
    /// <summary>Whether the left footer button (Cancel / Return to menu) shows: always but while a saved
    /// network loads (nothing to discard, and soon over), including while the host waits for
    /// Play now (where it stays in place as "Return to menu", keeping the two-button footer layout without moving Play now).</summary>
    internal static bool CancelShown(RoadGenerationProgress progress) => progress.Phase != RoadLifecycleManager.LoadingPhase;

    /// <summary>Whether the left footer button (Cancel / Return to menu) can be pressed in <paramref name="progress"/>: while
    /// preparing or generating, retrying a return to menu, or waiting for Play now when no logout is already stopping the
    /// background work (<paramref name="logoutWaiting"/>).</summary>
    internal static bool CancelEnabled(RoadGenerationProgress progress, bool logoutWaiting = false) =>
        progress.Phase == "Preparing" || progress.Phase == "Generating"
        || progress.Phase == "ReturningToMenu" || progress.Phase == "MenuFailed"
        || (progress.Phase == "Waiting" && !logoutWaiting);

    /// <summary>The left footer button's label: "Stopping generation…" while stopping, "Returning to menu…" while waiting for
    /// Play now and stopping background islands to leave (<paramref name="logoutWaiting"/>), "Return to menu" while waiting for
    /// Play now or retrying a return to menu, and Cancel otherwise.</summary>
    internal static string CancelLabel(RoadGenerationProgress progress, bool operatorRun = false, bool logoutWaiting = false) =>
        progress.Phase == "Stopping" ? "Stopping generation…"
        : progress.Phase == "Waiting" && logoutWaiting ? "Returning to menu…"
        : progress.Phase == "ReturningToMenu" || progress.Phase == "MenuFailed" || progress.Phase == "Waiting" ? "Return to menu"
        : operatorRun ? "Cancel, keep the roads as they were"
        : "Cancel and return to menu";

    /// <summary>The left footer button's hover explanation: keeping the published starting area while waiting for Play now,
    /// keeping the previous roads on an operator's run, or discarding an unfinished first-load network.</summary>
    internal static string CancelTooltip(RoadGenerationProgress progress, bool operatorRun = false) =>
        progress.Phase == "Waiting"
            ? "Keep the starting area's roads, stop background generation, and return to the menu."
        : operatorRun
            ? "Stop building this road network and keep the roads as they were. You stay in the world."
            : "Discard this unfinished road network and return to the menu. The world and character may still be saved.";

    /// <summary>The footer's buttons, each as its horizontal anchors on the panel (min, max), null when it is not shown: one
    /// alone is centred at half the width, as Cancel always was; both split the footer, Cancel left, Play now right.</summary>
    internal static ((float Min, float Max)? Cancel, (float Min, float Max)? Play) Footer(bool cancel, bool play) => (cancel, play) switch
    {
        (true, true) => ((.08f, .48f), (.52f, .92f)),
        (true, false) => ((.25f, .75f), null),
        (false, true) => (null, (.25f, .75f)),
        _ => (null, null),
    };

    /// <summary>Play now's label: why it waits while the starting area is built (the islands near the start,
    /// how many of them are done), and plain "Play now" once it can be pressed.</summary>
    internal static string PlayLabel(RoadGenerationProgress progress) =>
        PlayEnabled(progress) ? "Play now"
        : progress.Phase == "Generating" && progress.Total > 0 ? $"Play now: building the starting area ({progress.Completed} of {progress.Total})"
        : "Play now: preparing the starting area";

    /// <summary>What the panel's line under the summary says while the host waits.</summary>
    internal const string WaitingHint = "Wait here, or play now: the other islands' roads keep generating in the background while you play.";

    /// <summary>The summary while the starting area is built: said first, before the run's own summary.</summary>
    internal const string PreparingPrefix = "Preparing starting area · ";

    /// <summary>What the summary starts with: <see cref="PreparingPrefix"/> while the starting area is built (Play now offered,
    /// not yet possible), nothing otherwise; a run asked to stop offers no Play now (RoadLifecycleManager's snapshot), so a
    /// cancelled start says nothing of a starting area.</summary>
    internal static string SummaryPrefix(RoadGenerationProgress progress) => progress.PlayNow == RoadPlayNow.Preparing ? PreparingPrefix : "";

    /// <summary>What was built so far, under the summary, while Play now is offered: a line for the starting area and one for every chosen
    /// island, those of the background with it. Null where the run has no starting area.</summary>
    internal static string? TotalsText(RoadGenerationProgress progress)
    {
        if (!PlayShown(progress) || progress.Phase == "Preparing" || progress.Islands.Count == 0) return null;
        string Line(string name, System.Func<RoadIslandProgress, bool> of)
        {
            int islands = 0, done = 0, reached = 0, locations = 0, bridges = 0, staircases = 0;
            double kilometres = 0;
            foreach (RoadIslandProgress row in progress.Islands)
            {
                if (!of(row)) continue;
                islands++;
                if (row.Assignment == 0) continue;
                if (!row.Active) done++;
                reached += row.Reached; locations += row.Destinations; bridges += row.Bridges; staircases += row.Staircases;
                kilometres += row.Kilometres;
            }
            return $"{name} · {done} of {islands} islands done · {reached} of {locations} locations reached · {kilometres.ToString("F1", CultureInfo.InvariantCulture)} km"
                + $" · {Count(bridges, "bridge", "bridges")} · {Count(staircases, "staircase", "staircases")}";
        }
        return Line($"<color={StartingGold}>Starting area</color>", row => !row.Background) + "\n" + Line("All islands", _ => true);
    }

    /// <summary>The height (pixels) <see cref="TotalsText"/>'s two lines take under the summary; the rows start below them.</summary>
    internal const float TotalsStrip = 46f;

    /// <summary>The island rows the panel shows: the islands being built, the run's first, then those built in the background
    /// beside them (RoadIslandProgress.Background, numbered after the run's), and while the starting area is built those of its islands
    /// done already; while the host waits (Play now enabled), the
    /// starting area's islands as the run last showed them (finished, in their slots), so they stay on screen tagged
    /// "Starting area" in the colour Play now turns (the highlight goes with the button enabling), then every island built
    /// in the background so far (being built, or last built in its slot), untagged.</summary>
    internal static IReadOnlyList<RoadIslandProgress> ShownRows(RoadGenerationProgress progress)
    {
        if (!PlayShown(progress)) return progress.ActiveIslands;
        bool ready = PlayEnabled(progress);
        var rows = new List<RoadIslandProgress>();
        foreach (RoadIslandProgress island in progress.Islands)
            if (island.Assignment > 0 && (ready || island.Active || !island.Background)) rows.Add(island);
        rows.Sort((left, right) => left.Slot.CompareTo(right.Slot));
        return rows;
    }

    /// <summary>Whether the run's rows show the starting area's tag: while Play now is offered (the islands being built for the
    /// starting area, then, while the host waits, those built for it); a background island's row never does (<see cref="RowText"/>).</summary>
    internal static bool StartingRows(RoadGenerationProgress progress) => PlayShown(progress);

    /// <summary>The height (pixels) the waiting hint (<see cref="WaitingHint"/>) takes at the foot of the island rows while the
    /// starting area's rows are shown; the rows are laid out above it.</summary>
    internal const float HintStrip = 44f;

    /// <summary>The summary while the host waits: the starting area ready (its colour), the islands built, left and failed of
    /// every chosen island (no time left).</summary>
    internal static string WaitingSummary(RoadGenerationProgress progress) =>
        $"<color={StartingGold}>Starting area ready</color> · {progress.Completed - progress.Failed} built · {progress.Left} left"
        + (progress.Failed > 0 ? $" · {progress.Failed} failed" : "");

    /// <summary>A hosted staged first load's Play now press guard (a fresh press after it is enabled, by mouse,
    /// keyboard or controller alike). Frames are the game's frame count. A press counts only in a frame after the one Play now
    /// became pressable, and a pointer's only when it went down after that too, so a button held through its enabling (a mouse
    /// held over it, a key or controller button held down) never starts the game. Back is never a press.</summary>
    internal sealed class FreshPress
    {
        private bool enabled;
        private long enabledAt = long.MaxValue, pointerDownAt = long.MinValue;
        /// <summary>Play now is pressable (<paramref name="on"/>) in <paramref name="frame"/>: the first frame it is counts.</summary>
        internal void Enabled(bool on, long frame)
        {
            if (on && !enabled) enabledAt = frame;
            enabled = on;
        }
        /// <summary>A pointer went down on Play now in <paramref name="frame"/>.</summary>
        internal void PointerDown(long frame) => pointerDownAt = frame;
        /// <summary>Whether a press in <paramref name="frame"/> (a pointer's click when <paramref name="pointer"/>, else a submit)
        /// counts.</summary>
        internal bool Accepts(long frame, bool pointer) => enabled && frame > enabledAt && (!pointer || pointerDownAt > enabledAt);
    }

    /// <summary>The three text lines of one island's row. Pure: formatted only when the owner publishes a new snapshot.
    /// <paramref name="starting"/>: a hosted staged first load's rows (<see cref="StartingRows"/>), the starting area's tagged in
    /// its colour (<see cref="StartingGold"/>); an island built in the background (RoadIslandProgress.Background) is not tagged.</summary>
    internal static string RowText(RoadIslandProgress row, bool starting = false)
    {
        var c = CultureInfo.InvariantCulture;
        string doing = StageLabel(row);
        if (row.Destination != null && row.Stage == "Connecting")
            doing += $" to {FriendlyName(row.Destination)} ({row.DestinationMetres.ToString("N0", c)} m)";
        string locations = $"{row.Processed} of {row.Destinations} locations · {row.Reached} reached · {row.Unreached} unreached";
        var built = new StringBuilder(row.Kilometres.ToString("F1", c)).Append(" km");
        if (row.Bridges > 0) built.Append(" · ").Append(Count(row.Bridges, "bridge", "bridges"));
        if (row.Staircases > 0) built.Append(" · ").Append(Count(row.Staircases, "staircase", "staircases"));
        built.Append(" · ").Append(Duration(row.IslandSeconds));
        return $"Island {row.Island} · {(starting && !row.Background ? $"<color={StartingGold}>Starting area</color> · " : "")}{doing}\n<size=85%>{locations}\n{built}</size>";
    }
}
