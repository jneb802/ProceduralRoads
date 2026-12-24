using System.Linq;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class RoadGenerationPanelTests
{
    [Fact]
    public void IslandsAlternateBetweenTheTwoColumns()
    {
        var cells = Enumerable.Range(0, 7).Select(RoadGenerationPanel.Cell).ToArray();
        Assert.Equal(new[] { (0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2), (0, 3) }, cells);
    }

    [Fact]
    public void OneIslandIsTheLeftColumnOfTheSameTwoColumnLayout()
    {
        Assert.Equal(2, RoadGenerationPanel.Columns);
        Assert.Equal((0, 0), RoadGenerationPanel.Cell(0));
    }

    [Theory]
    [InlineData(300f)]
    [InlineData(546f)]
    [InlineData(900f)]
    [InlineData(5000f)]
    public void FewIslandsKeepTheNaturalSizeThatDependsOnlyOnTheViewport(float height)
    {
        var (font, row, shown, hidden) = RoadGenerationPanel.Metrics(height, 2);
        Assert.InRange(font, 12f, 20f);
        Assert.True(row > font * 3f);
        Assert.Equal((font, row, 2, 0), RoadGenerationPanel.Metrics(height, 2));
        Assert.Equal(0, hidden);
        Assert.Equal(2, shown);
    }

    [Fact]
    public void ALargerViewportNeverShrinksTheText()
    {
        for (int islands = 1; islands <= 40; islands++)
            Assert.True(RoadGenerationPanel.Metrics(900f, islands).FontSize >= RoadGenerationPanel.Metrics(400f, islands).FontSize);
    }

    [Fact]
    public void FifteenIslandsOnAFullHdPanelFitByShrinkingTheRows()
    {
        // In game: viewport ~546 px high, eight rows of 79 px did not fit and the last one ran under the Cancel button.
        var (font, row, shown, hidden) = RoadGenerationPanel.Metrics(546f, 15);
        Assert.Equal(15, shown);
        Assert.Equal(0, hidden);
        Assert.True(8 * row <= 546f + .01f);
        Assert.True(font < RoadGenerationPanel.Metrics(546f, 2).FontSize && font >= RoadGenerationPanel.MinFontSize);
    }

    [Theory]
    [InlineData(200f)]
    [InlineData(300f)]
    [InlineData(546f)]
    [InlineData(900f)]
    [InlineData(1400f)]
    public void EveryIslandCountFitsTheViewportOrIsSummarisedInTheLastCell(float height)
    {
        for (int islands = 1; islands <= 64; islands++)
        {
            var (font, row, shown, hidden) = RoadGenerationPanel.Metrics(height, islands);
            int lines = (shown + RoadGenerationPanel.Columns - 1) / RoadGenerationPanel.Columns;
            Assert.True(lines * row <= height + .01f, $"{islands} islands at {height}: {lines} lines of {row}");
            Assert.True(font >= RoadGenerationPanel.MinFontSize);
            // Nothing is lost: every island is a cell, or counted by the summary cell.
            Assert.Equal(islands, hidden == 0 ? shown : shown - 1 + hidden);
            if (hidden > 0) Assert.True(hidden >= 2, "a summary cell must replace at least two islands");
        }
    }

    [Fact]
    public void ARoomyViewportShowsEveryIslandWithNoSummary()
    {
        Assert.Equal(0, RoadGenerationPanel.Metrics(1400f, 30).Hidden);
        Assert.True(RoadGenerationPanel.Metrics(200f, 30).Hidden > 0);
    }

    private static RoadIslandProgress Row(string stage = "Connecting", int processed = 18, int destinations = 40, int reached = 15,
        double metres = 12400, int pricesCompleted = 0, int pricesTotal = 0, double seconds = 252, int unreached = 3,
        int bridges = 6, int staircases = 9, string? destination = "Crypt4", double destinationMetres = 340) =>
        new(0, 3, 1, true, stage, processed, destinations, reached, metres, pricesCompleted, pricesTotal, 0, 0, seconds,
            unreached, bridges, staircases, destination, destinationMetres);

    [Fact]
    public void RowTextSaysWhatTheIslandIsDoingAndWhatItHasDoneAndHowLongItHasRun()
    {
        Assert.Equal("Island 3 · Building roads to Crypt4 (340 m)\n<size=85%>18 of 40 locations · 15 reached · 3 unreached\n12.4 km · 6 bridges · 9 staircases · 4m 12s</size>",
            RoadGenerationPanel.RowText(Row()));
    }

    [Fact]
    public void TheStartingAreaAndEveryIslandAreSummedAndTheStartingIslandsDoneStayShown()
    {
        RoadIslandProgress Island(int slot, bool active, bool background, bool started = true) => new(slot, slot + 1, started ? 1 : 0, active,
            active ? "Connecting" : started ? "Finished" : "Waiting", started ? 9 : 0, started ? 10 : 0, started ? 8 : 0, started ? 1500 : 0, 0, 0, 0, 0, 60,
            unreached: 1, bridges: started ? 1 : 0, staircases: started ? 2 : 0, background: background);
        var islands = System.Array.AsReadOnly(new[] { Island(0, false, false), Island(1, true, false), Island(2, false, true), Island(3, true, true), Island(4, false, true, started: false) });
        var building = new RoadGenerationProgress(1, "Generating", 1, 2, 60, null, islands, 6, null, 0, RoadPlayNow.Preparing);
        string[] lines = RoadGenerationPanel.TotalsText(building)!.Split((char)10);
        Assert.EndsWith("1 of 2 islands done · 16 of 20 locations reached · 3.0 km · 2 bridges · 4 staircases", lines[0]);
        Assert.Contains("Starting area", lines[0]);
        Assert.Equal("All islands · 2 of 5 islands done · 32 of 40 locations reached · 6.0 km · 4 bridges · 8 staircases", lines[1]);
        // The starting islands, done or not, and those of the background being built.
        Assert.Equal(new[] { 1, 2, 4 }, RoadGenerationPanel.ShownRows(building).Select(r => r.Island));
        Assert.Null(RoadGenerationPanel.TotalsText(new RoadGenerationProgress(1, "Generating", 1, 2, 60, null, islands, 6)));
    }

    [Fact]
    public void RowTextHasNoStepsSearchingOrStageSeconds()
    {
        string text = RoadGenerationPanel.RowText(Row());
        Assert.DoesNotContain("steps", text);
        Assert.DoesNotContain("searching", text);
        Assert.DoesNotContain("processed", text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(30)]
    public void NoTimeLeftIsShownAtAnyProgress(int processed)
    {
        string text = RoadGenerationPanel.RowText(Row(processed: processed, destinations: 40, seconds: 90));
        Assert.DoesNotContain("left", text);
        Assert.DoesNotContain("~", text);
        Assert.EndsWith("1m 30s</size>", text);
    }

    [Fact]
    public void StagesAreRenamedForTheDisplayOnly()
    {
        Assert.Contains("Planning routes 3/12", RoadGenerationPanel.RowText(Row("Pricing", pricesCompleted: 3, pricesTotal: 12)));
        Assert.DoesNotContain("Pricing", RoadGenerationPanel.RowText(Row("Pricing", pricesCompleted: 3, pricesTotal: 12)));
        Assert.DoesNotContain("Crypt4", RoadGenerationPanel.RowText(Row("Pricing", pricesCompleted: 3, pricesTotal: 12)));
        Assert.Contains("Building roads", RoadGenerationPanel.RowText(Row("Connecting")));
        Assert.Contains("Fitting terrain", RoadGenerationPanel.RowText(Row("Fitting")));
        Assert.DoesNotContain("Crypt4", RoadGenerationPanel.RowText(Row("Fitting")));
    }

    [Fact]
    public void BuiltCountsAreSingularOrOmittedAndNoDestinationIsNotShown()
    {
        string text = RoadGenerationPanel.RowText(Row(bridges: 1, staircases: 0, destination: null));
        Assert.Contains("12.4 km · 1 bridge · 4m 12s", text);
        Assert.DoesNotContain("staircase", text);
        Assert.StartsWith("Island 3 · Building roads\n", text);
    }

    [Theory]
    [InlineData("Crypt4", "Crypt4")]
    [InlineData("Mistlands_DvergrBossEntrance1", "Dvergr Boss Entrance1")]
    [InlineData("StoneTowerRuins03", "Stone Tower Ruins03")]
    [InlineData("Hildir_cave", "Hildir cave")]
    [InlineData("Mistlands_GuardTower3_ruined_new", "Guard Tower3 ruined new")]
    public void FriendlyNamesDropTheBiomePrefixAndSplitWords(string prefab, string expected) =>
        Assert.Equal(expected, RoadGenerationPanel.FriendlyName(prefab));

    [Fact]
    public void TheBarFractionIsSettledOverLocations()
    {
        Assert.Equal(.45f, RoadGenerationPanel.Fraction(Row()), 3);
        Assert.Equal(0f, RoadGenerationPanel.Fraction(Row(processed: 0, destinations: 0)));
    }

    [Fact]
    public void ReplacementRoundsLeaveTheTotalsAndTheBarConsistentAndNeverBackwards()
    {
        // Production path: the island's activity as RouteIsland drives it. Four chosen destinations settle (two end unreached),
        // then ReplaceUnreachedRounds appends picks to the same list and the planner measures after each one, as the rounds do.
        var owner = new RoadIslandActivity(1, 1);
        var token = owner.Claim(1, 4);
        var locations = Enumerable.Range(0, 4).Select(i => ($"L{i}", new UnityEngine.Vector3(100f * i, 0f, 0f), 20f)).ToList();
        var reachedNames = new System.Collections.Generic.HashSet<string> { "L0", "L1" };
        var seen = new System.Collections.Generic.List<RoadIslandProgress>();
        void Observe() => seen.Add(owner.Snapshot()[0]);
        void Measure() { token.Measured(locations.Select(d => reachedNames.Contains(d.Item1)).ToArray()); Observe(); }
        for (int i = 0; i < 4; i++) { token.Settled(i, reachedNames.Contains(locations[i].Item1)); Measure(); }
        int picked = 0;
        RoadNetworkGenerator.ReplaceUnreachedRounds(locations, d => reachedNames.Contains(d.name),
            (kept, tried, count) => Enumerable.Range(0, count).Select(_ => ($"R{picked++}", new UnityEngine.Vector3(5000f + 100f * picked, 0f, 0f), 20f)).ToList(),
            (picks, kept, number) =>
            {
                Measure();
                if (number == 1) reachedNames.Add(picks[0].name);   // one replacement reached, one not: a second round follows
                Measure();
            });
        Measure();
        Assert.True(locations.Count > 4, "the rounds must have added picks");
        Assert.All(seen, row => Assert.Equal(4, row.Destinations));
        Assert.All(seen, row => Assert.InRange(row.Reached + row.Unreached, 0, row.Destinations));
        Assert.All(seen, row => Assert.True(row.Processed <= row.Destinations));
        for (int i = 1; i < seen.Count; i++)
            Assert.True(RoadGenerationPanel.Fraction(seen[i]) >= RoadGenerationPanel.Fraction(seen[i - 1]), $"the bar went back at observation {i}");
        var last = seen[seen.Count - 1];
        Assert.Equal(1f, RoadGenerationPanel.Fraction(last));
        Assert.Contains("4 of 4 locations · 2 reached · 2 unreached", RoadGenerationPanel.RowText(last));
    }

    private static RoadGenerationProgress Snapshot(string phase, RoadPlayNow playNow, int completed = 0, int total = 0, int failed = 0,
        int left = 0, System.Collections.Generic.IList<RoadIslandProgress>? islands = null) =>
        new(7, phase, completed, total, 30, failed: failed, playNow: playNow, left: left,
            islands: islands == null ? null : new System.Collections.ObjectModel.ReadOnlyCollection<RoadIslandProgress>(islands));

    private static RoadIslandProgress Slot(int slot, int island, long assignment, bool active, string stage) =>
        new(slot, island, assignment, active, stage, 4, 4, 3, 2100, 0, 0, 0, 0, 95, 1);

    /// <summary>The starting area's tag goes with Play now enabling, not away with it. While the starting area is
    /// built the panel shows its islands, being built and done, tagged; once the host waits (Play now enabled) the waiting snapshot carries
    /// the run's last rows and the panel shows the starting area's islands as they finished (every slot an island was built in,
    /// in slot order; never an empty slot, no new drawing), still tagged in Play now's colour; with no Play now no row is tagged.</summary>
    [Fact]
    public void TheStartingAreasRowsStayTaggedWhilePlayNowIsEnabled()
    {
        var building = new[] { Slot(0, 1, 1, true, "Connecting"), Slot(1, 2, 1, false, "Finished"), Slot(2, 0, 0, false, "Waiting") };
        var preparing = Snapshot("Generating", RoadPlayNow.Preparing, 1, 2, islands: building);
        Assert.Equal(new[] { 1, 2 }, RoadGenerationPanel.ShownRows(preparing).Select(r => r.Island));
        Assert.True(RoadGenerationPanel.StartingRows(preparing));

        var finished = new[] { Slot(0, 3, 2, false, "Finished"), Slot(1, 2, 1, false, "Finished"), Slot(2, 0, 0, false, "Waiting") };
        var ready = Snapshot("Waiting", RoadPlayNow.Ready, 2, 5, left: 3, islands: finished);
        Assert.True(RoadGenerationPanel.PlayEnabled(ready));
        Assert.Empty(ready.ActiveIslands);
        Assert.Equal(new[] { 3, 2 }, RoadGenerationPanel.ShownRows(ready).Select(r => r.Island));
        Assert.True(RoadGenerationPanel.StartingRows(ready));
        Assert.StartsWith("Island 3 · <color=#ebc76e>Starting area</color> · Finished\n",
            RoadGenerationPanel.RowText(RoadGenerationPanel.ShownRows(ready)[0], RoadGenerationPanel.StartingRows(ready)));

        var other = Snapshot("Generating", RoadPlayNow.None, 1, 2, islands: building);
        Assert.False(RoadGenerationPanel.StartingRows(other));
        Assert.Equal(new[] { 1 }, RoadGenerationPanel.ShownRows(other).Select(r => r.Island));
    }

    /// <summary>A start stopped before Play now is enabled says nothing of a starting area: its snapshot offers no Play now
    /// (RoadLifecycleManager, test GenerationProgressTests.ACancelledHostedStartOffersNoPlayNow), so the footer shows Cancel
    /// alone (its label "Stopping generation…" or "Return to menu"), no Play now label, no "Preparing starting area" prefix and
    /// no tagged row.</summary>
    [Theory]
    [InlineData("Stopping")]
    [InlineData("ReturningToMenu")]
    [InlineData("MenuFailed")]
    public void AStoppedStartSaysNothingOfAStartingArea(string phase)
    {
        var stopped = Snapshot(phase, RoadPlayNow.None, 1, 3);
        Assert.False(RoadGenerationPanel.PlayShown(stopped));
        var (cancel, play) = RoadGenerationPanel.Footer(RoadGenerationPanel.CancelShown(stopped), RoadGenerationPanel.PlayShown(stopped));
        Assert.Equal((.25f, .75f), cancel);
        Assert.Null(play);
        Assert.Equal("", RoadGenerationPanel.SummaryPrefix(stopped));
        Assert.False(RoadGenerationPanel.StartingRows(stopped));
        Assert.Equal(RoadGenerationPanel.PreparingPrefix, RoadGenerationPanel.SummaryPrefix(Snapshot("Generating", RoadPlayNow.Preparing, 1, 3)));
    }

    /// <summary>The footer (Play now in the generation panel): one button alone is centred at half the width; with both Cancel /
    /// Return to menu and Play now shown, the two split the footer without overlapping, each wide enough for its label at a
    /// narrow panel (TMP shrinks it down to 12).</summary>
    [Fact]
    public void TheFooterSplitsForPlayNowAndCentresWhicheverStandsAlone()
    {
        var alone = RoadGenerationPanel.Footer(cancel: true, play: false);
        Assert.Equal((.25f, .75f), alone.Cancel);
        Assert.Null(alone.Play);
        var ready = RoadGenerationPanel.Footer(cancel: false, play: true);
        Assert.Null(ready.Cancel);
        Assert.Equal((.25f, .75f), ready.Play);
        var (cancel, play) = RoadGenerationPanel.Footer(cancel: true, play: true);
        Assert.True(cancel!.Value.Max < play!.Value.Min, "the buttons overlap");
        Assert.True(cancel.Value.Max - cancel.Value.Min >= .38f && play.Value.Max - play.Value.Min >= .38f);
        Assert.Equal(.5f, (cancel.Value.Max + play.Value.Min) / 2, 3);
    }

    /// <summary>Which buttons show and what Play now says: no Play now on any other generation; disabled and saying
    /// why while the starting area is prepared and built (how many of its islands are done); "Play now" in the starting area's
    /// colour once the host waits, with the left button staying in place as "Return to menu" so the two-button footer never
    /// shifts; a stopped run never enables it.</summary>
    [Fact]
    public void PlayNowShowsOnlyForAHostedStagedFirstLoadAndSaysWhyItWaits()
    {
        var other = Snapshot("Generating", RoadPlayNow.None, 1, 3);
        Assert.False(RoadGenerationPanel.PlayShown(other));
        Assert.True(RoadGenerationPanel.CancelShown(other));
        var preparing = Snapshot("Preparing", RoadPlayNow.Preparing);
        Assert.True(RoadGenerationPanel.PlayShown(preparing) && RoadGenerationPanel.CancelShown(preparing));
        Assert.False(RoadGenerationPanel.PlayEnabled(preparing));
        Assert.Equal("Play now: preparing the starting area", RoadGenerationPanel.PlayLabel(preparing));
        var building = Snapshot("Generating", RoadPlayNow.Preparing, 1, 3);
        Assert.False(RoadGenerationPanel.PlayEnabled(building));
        Assert.Equal("Play now: building the starting area (1 of 3)", RoadGenerationPanel.PlayLabel(building));
        Assert.False(RoadGenerationPanel.PlayEnabled(Snapshot("Stopping", RoadPlayNow.Preparing, 1, 3)));
        var ready = Snapshot("Waiting", RoadPlayNow.Ready, 4, 16, left: 12);
        Assert.True(RoadGenerationPanel.PlayEnabled(ready));
        Assert.True(RoadGenerationPanel.CancelShown(ready));
        Assert.Equal("Play now", RoadGenerationPanel.PlayLabel(ready));
        Assert.Equal("<color=#ebc76e>Starting area ready</color> · 4 built · 12 left", RoadGenerationPanel.WaitingSummary(ready));
        Assert.Equal("<color=#ebc76e>Starting area ready</color> · 3 built · 12 left · 1 failed",
            RoadGenerationPanel.WaitingSummary(Snapshot("Waiting", RoadPlayNow.Ready, 4, 16, failed: 1, left: 12)));
        Assert.Equal("Starting area ready: 3 of 16 islands built, 12 left, 1 failed", Snapshot("Waiting", RoadPlayNow.Ready, 4, 16, failed: 1, left: 12).Text);
    }

    /// <summary>Once the starting area is ready (phase "Waiting"), the footer keeps the exact same two-button layout as while
    /// preparing/generating (left .08..48, right .52..92) with the left button labelled "Return to menu", disabled while a
    /// logout stops background islands, and explaining that the starting area's roads are kept.</summary>
    [Fact]
    public void WaitingFooterKeepsTwoButtonLayoutWithReturnToMenu()
    {
        var building = Snapshot("Generating", RoadPlayNow.Preparing, 1, 3);
        var ready = Snapshot("Waiting", RoadPlayNow.Ready, 4, 16, left: 12);

        var buildingFooter = RoadGenerationPanel.Footer(RoadGenerationPanel.CancelShown(building), RoadGenerationPanel.PlayShown(building));
        var waitingFooter = RoadGenerationPanel.Footer(RoadGenerationPanel.CancelShown(ready), RoadGenerationPanel.PlayShown(ready));
        Assert.Equal(((.08f, .48f), (.52f, .92f)), buildingFooter);
        Assert.Equal(buildingFooter, waitingFooter);

        Assert.Equal("Return to menu", RoadGenerationPanel.CancelLabel(ready));
        Assert.Equal("Returning to menu…", RoadGenerationPanel.CancelLabel(ready, logoutWaiting: true));
        Assert.Equal("Cancel and return to menu", RoadGenerationPanel.CancelLabel(building));
        Assert.Equal("Cancel, keep the roads as they were", RoadGenerationPanel.CancelLabel(building, operatorRun: true));
        Assert.Equal("Stopping generation…", RoadGenerationPanel.CancelLabel(Snapshot("Stopping", RoadPlayNow.None)));
        Assert.Equal("Return to menu", RoadGenerationPanel.CancelLabel(Snapshot("ReturningToMenu", RoadPlayNow.None)));
        Assert.Equal("Return to menu", RoadGenerationPanel.CancelLabel(Snapshot("MenuFailed", RoadPlayNow.None)));

        Assert.True(RoadGenerationPanel.CancelEnabled(ready, logoutWaiting: false));
        Assert.False(RoadGenerationPanel.CancelEnabled(ready, logoutWaiting: true));
        Assert.False(RoadGenerationPanel.CancelEnabled(Snapshot("Finalizing", RoadPlayNow.Preparing)));
        Assert.False(RoadGenerationPanel.CancelEnabled(Snapshot("Stopping", RoadPlayNow.None)));

        Assert.Equal("Keep the starting area's roads, stop background generation, and return to the menu.",
            RoadGenerationPanel.CancelTooltip(ready));
        Assert.Contains("Discard this unfinished road network", RoadGenerationPanel.CancelTooltip(building));
        Assert.Contains("keep the roads as they were", RoadGenerationPanel.CancelTooltip(building, operatorRun: true));
    }

    /// <summary>The starting area's islands (every island the panel shows before Play now) are tagged in the colour Play now turns
    /// when it can be pressed; any other run's rows are as they were.</summary>
    [Fact]
    public void TheStartingAreasIslandsAreTaggedInPlayNowsColour()
    {
        Assert.Equal("Island 3 · <color=#ebc76e>Starting area</color> · Building roads to Crypt4 (340 m)\n<size=85%>18 of 40 locations · 15 reached · 3 unreached\n12.4 km · 6 bridges · 9 staircases · 4m 12s</size>",
            RoadGenerationPanel.RowText(Row(), starting: true));
        Assert.Equal(RoadGenerationPanel.RowText(Row()), RoadGenerationPanel.RowText(Row(), starting: false));
    }

    /// <summary>A fresh press after Play now is enabled: a submit or click in the frame it became pressable, a
    /// mouse held down over it from before, or any press while disabled, starts nothing; a new press after does. Disabling and
    /// enabling again asks for a new press again.</summary>
    [Fact]
    public void PlayNowTakesOnlyAFreshPressAfterItIsEnabled()
    {
        var press = new RoadGenerationPanel.FreshPress();
        Assert.False(press.Accepts(1, pointer: false));
        press.PointerDown(5);
        press.Enabled(true, 10);
        Assert.False(press.Accepts(10, pointer: false), "a submit in the frame it was enabled");
        Assert.False(press.Accepts(11, pointer: true), "a mouse held down from before it was enabled");
        Assert.True(press.Accepts(11, pointer: false));
        press.PointerDown(12);
        Assert.True(press.Accepts(12, pointer: true));
        press.Enabled(true, 20);
        Assert.True(press.Accepts(13, pointer: true), "staying enabled keeps its first frame");
        press.Enabled(false, 30);
        Assert.False(press.Accepts(31, pointer: false));
        press.Enabled(true, 40);
        Assert.False(press.Accepts(41, pointer: true));
        Assert.True(press.Accepts(41, pointer: false));
    }
}
