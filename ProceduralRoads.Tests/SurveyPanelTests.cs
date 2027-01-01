using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The survey's lines in the game's box for the piece in hand, laid out in the widths of the game's font: none lies over another,
/// whatever a refusal says.</summary>
public class SurveyPanelTests
{
    // The game's box: as wide and high as it is, how far its title and description reach down, how high its foot is over the screen's, and
    // where the lowest of the bars over it starts.
    private const float Wide = 410f, High = 162.65f, Over = 87.84f, FootOfBox = 75f, BarsFrom = 301f;

    /// <summary>The advances of the font's characters from the space on, and of one it draws otherwise, in hundredths of its size; and a line's height.</summary>
    private static readonly int[] Advance =
    {
        29, 28, 36, 62, 55, 78, 65, 22, 34, 34, 46, 52, 25, 41, 25, 41, 57, 40, 54, 53, 56, 54, 55, 51, 55, 55, 27, 26, 51, 54, 51, 48,
        83, 63, 60, 60, 64, 55, 53, 64, 65, 31, 45, 61, 52, 81, 68, 67, 58, 69, 61, 56, 55, 65, 60, 88, 60, 57, 58, 37, 42, 37, 50, 53,
        32, 51, 54, 47, 54, 50, 36, 54, 54, 26, 26, 51, 27, 79, 54, 52, 54, 54, 39, 45, 36, 54, 49, 72, 49, 50, 47, 36, 28, 37, 52,
    };
    private const float LineHeight = 1.237f, BoldWider = 1.05f;

    private static float Width(string text, float size) => text.Sum(c => c >= ' ' && c - ' ' < Advance.Length ? Advance[c - ' '] : 60) * 0.01f * size * BoldWider;

    /// <summary>How many lines <paramref name="text"/> takes, broken between words.</summary>
    private static int Lines(string text, float size)
    {
        float wide = Wide - SurveyPanel.Sides - 2f * SurveyPanel.PadAside;
        int lines = 0;
        foreach (string line in Regex.Replace(text, "<[^>]*>", "").Split('\n'))
        {
            lines++;
            float at = 0f;
            foreach (string word in line.Split(' '))
            {
                float w = Width(word, size);
                if (at > 0f && at + w > wide) { lines++; at = 0f; }
                at += w + Width(" ", size);
            }
        }
        return lines;
    }

    private static float Block(string body, string keys)
    {
        float Text(string text, float size, float spacing) => Lines(text, size) * size * (LineHeight + spacing / 100f);
        return 2f * SurveyPanel.PadOver + SurveyPanel.Divider + SurveyPanel.Spacing + Text(keys, SurveyPanel.ControlsSize, SurveyPanel.ControlsLineSpacing)
            + (body.Length > 0 ? SurveyPanel.Spacing + Text(body, SurveyPanel.BodySize, SurveyPanel.BodyLineSpacing) : 0f);
    }

    private static readonly string[] Keys =
    {
        "[LMB] Place Survey Stake",
        "[LMB] Place Survey Stake   [T] Walk the Route\n[Delete] Undo   [Shift+Delete] Clear",
        "[RT] Place Survey Stake   [LB+X] Walk the Route\n[LB+B] Undo",
        "[LB+X] Place Survey Stake\n[LB+B] Undo",
    };

    /// <summary>Each refusal of <see cref="RoadExtensionMessages"/>, at its longest, its spot <paramref name="away"/> metres off.</summary>
    private static List<RoadExtensionRefusal> Refusals(float away)
    {
        Vector2 me = default, at = new(-away, away);
        return new List<RoadExtensionRefusal>
        {
            RoadExtensionMessages.Disabled(), RoadExtensionMessages.NetworkNotReady(), RoadExtensionMessages.NoNetworkOnIsland(), RoadExtensionMessages.IslandStaging(),
            RoadExtensionMessages.TooFarFromRoadAnchor(20f, me, at), RoadExtensionMessages.CannotConnectToNetwork(350f, me, at), RoadExtensionMessages.AlreadyConnected(at),
            RoadExtensionMessages.ExceedsMaxLength(1379f, 1350f, at), RoadExtensionMessages.TooManyGuideMarks(24),
            RoadExtensionMessages.TooSteep(me, at), RoadExtensionMessages.EarthworkTooDeep(me, at), RoadExtensionMessages.WaterOrBridgeLimit(120f, 100f, me, at),
            RoadExtensionMessages.WaterOrBridgeLimit(0f, 100f, me, at), RoadExtensionMessages.TranslatePlannerRefusal(PlannerRefusalKind.FillsARiver, at, me),
            RoadExtensionMessages.ForeignBuildOrWard(me, at), RoadExtensionMessages.ProtectedZone(me, at), RoadExtensionMessages.OwnBuildConfirmation(me, at), RoadExtensionMessages.ProtectedLandmark(me, at),
            RoadExtensionMessages.AnotherRoadInTheWay(me, at), RoadExtensionMessages.NeedsConstructionYard(), RoadExtensionMessages.CraftingStationRequired(), RoadExtensionMessages.NetworkChanged(),
            RoadExtensionMessages.ServerBusy(), RoadExtensionMessages.BuildingFailed(), RoadExtensionMessages.PathVerificationFailed(me, at), RoadExtensionMessages.AuthorizerRefused(""), RoadExtensionMessages.UnderWater(me, at),
            RoadExtensionMessages.OutOfWorld(), RoadExtensionMessages.SearchBudgetExceeded(me, at), RoadExtensionMessages.InvalidPath(), RoadExtensionMessages.InsufficientMaterials("200 Stone, 100 Wood"),
            RoadExtensionMessages.YardNotPlaced(RoadExtensionMessages.YardOnOthersLand),
            RoadExtensionMessages.YardNotPlaced(RoadExtensionMessages.YardOnProtectedLand),
        };
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(35f)]
    [InlineData(200f)]
    public void WhateverARefusalSaysTheBoxHoldsItUnderTheGamesOwnLines(float away)
    {
        List<RoadExtensionRefusal> refusals = Refusals(away);
        Assert.Equal(Enum.GetValues(typeof(RoadExtensionRefusalCode)).Length - 1, refusals.Select(r => r.Code).Distinct().Count());
        bool grown = false;
        foreach (RoadExtensionRefusal refusal in refusals)
            foreach ((bool tried, bool headed) in new[] { (false, false), (true, false), (false, true), (true, true) })
                foreach (string keys in Keys)
                {
                    float lines = Block(RoadExtensionMessages.Said(refusal, tried, headed), keys), high = SurveyPanel.Height(High, Over, lines);
                    Assert.True(high >= High && SurveyPanel.Foot + lines <= high - Over, $"{refusal.Message}: {lines:F0} high in a box of {high:F0}");
                    // Under a longer description they are as far from it.
                    foreach (float more in new[] { 17f, 34f, 68f })
                        Assert.True(SurveyPanel.Foot + lines + SurveyPanel.Gap <= SurveyPanel.Height(High, Over + more, lines) - Over - more + 0.01f);
                    Assert.True(FootOfBox + high <= BarsFrom, $"{refusal.Message}: the box reaches up to {FootOfBox + high:F0}, over the bars");
                    grown |= high > High + 1f;
                }
        Assert.True(grown);
    }

    [Fact]
    public void WithRoomEnoughTheBoxIsAsHighAsTheGameHasIt() =>
        Assert.Equal(High, SurveyPanel.Height(High, Over, Block("", Keys[2])));

    /// <summary>What the piece costs stands at the foot of the box: the lines are over it, and still under the game's own.</summary>
    [Fact]
    public void WhatThePieceCostsHasItsOwnRoom()
    {
        const float costs = 60f;
        float lines = Block("The ground is too steep for Road Supplies.", Keys[2]), high = SurveyPanel.Height(High, Over, lines, costs);
        Assert.True(SurveyPanel.LinesFrom(costs) > costs && SurveyPanel.LinesFrom(costs) + lines <= high - Over);
        Assert.Equal(SurveyPanel.Foot, SurveyPanel.LinesFrom(0f));
        var fitted = new SurveyPanel.Fitted();
        bool Due(int shown) => fitted.Due(this, default, "", "", "", "", "", shown);
        Assert.Equal(new[] { true, true, false, true }, new[] { Due(0), Due(0), Due(0), Due(2) });
    }

    /// <summary>Each kind a road is built in is named once, after a mark in the dye its ribbons have.</summary>
    [Fact]
    public void TheLegendHasEveryKindInItsOwnColour()
    {
        Assert.Equal("<nobr><size=88%><color=#65C474>*</color> Road  <color=#D4A242>*</color> Earth  <color=#56BAC1>*</color> Bridge  <color=#B16DC1>*</color> Stair</size></nobr>", RouteKinds.Legend("*"));
        Assert.Equal(Enum.GetValues(typeof(PreviewDotKind)).Cast<PreviewDotKind>().Where(k => k != PreviewDotKind.Refused), RouteKinds.Built.Select(k => k.kind));
    }

    /// <summary>One line more at most, and none that says again what the message says, or tells of a search where none can help.</summary>
    [Fact]
    public void ARefusalSaysNothingTwice()
    {
        const string tried = "Every way to here was tried.", nearer = "Place a survey stake nearer a road first, and go on from there.";
        Vector2 me = default, near = new(0f, 30f), far = new(0f, 200f);
        string Said(RoadExtensionRefusal r) => RoadExtensionMessages.Said(r, everyWayTried: true, headed: false);
        Assert.Equal(RoadExtensionMessages.ExceedsMaxLength(379f, 350f, near).Message, Said(RoadExtensionMessages.ExceedsMaxLength(379f, 350f, near)));
        Assert.Equal(RoadExtensionMessages.InvalidPath().Message, Said(RoadExtensionMessages.InvalidPath()));
        Assert.Equal(RoadExtensionMessages.TooSteep(me, near).Message + "\n" + tried, Said(RoadExtensionMessages.TooSteep(me, near)));
        Assert.Equal(RoadExtensionMessages.TooSteep(me, far).Message + "\n" + nearer, Said(RoadExtensionMessages.TooSteep(me, far)));
        Assert.DoesNotContain(nearer, Said(RoadExtensionMessages.SearchBudgetExceeded(me, far)));
        Assert.DoesNotContain(tried, RoadExtensionMessages.Said(RoadExtensionMessages.TooSteep(me, near), everyWayTried: false, headed: false));
        foreach (RoadExtensionRefusal r in Refusals(35f).Concat(Refusals(200f)))
            Assert.InRange(Regex.Matches(Said(r), "Try another spot").Count, 0, 1);
    }

    /// <summary>A yard refused where it was asked for leaves the road to be asked for again; a road another mod refuses does not.</summary>
    [Fact]
    public void AYardsPlaceIsNotOfTheRoad() => Assert.Equal((true, false, false), (RoadExtensionMessages.IsNotOfTheRoad(RoadExtensionRefusalCode.YardNotPlaced),
        RoadExtensionMessages.IsNotOfTheRoad(RoadExtensionRefusalCode.AuthorizerRefused), RoadExtensionMessages.IsNotOfTheRoad(RoadExtensionRefusalCode.TooSteep)));

    /// <summary>Every refusal has a headline that fits its line, naming what it is for; and what stands under it does not say it again.</summary>
    [Fact]
    public void ARefusalIsHeadedByWhatItIsFor()
    {
        Vector2 me = default, near = new(0f, 30f);
        string[] plain = Refusals(35f).Where(r => RoadExtensionMessages.Headline(r) == "The way is barred").Select(r => r.Code.ToString()).ToArray();
        Assert.Equal(new[] { "Disabled", "NetworkNotReady", "IslandStaging", "InsufficientMaterials", "NetworkChanged", "ServerBusy", "PathVerificationFailed",
            "AuthorizerRefused", "OutOfWorld", "SearchBudgetExceeded", "InvalidPath", "InsufficientMaterials" }, plain);
        Assert.Equal("The way is barred", RoadExtensionMessages.Headline(null));
        foreach (RoadExtensionRefusal r in Refusals(35f))
        {
            string head = RoadExtensionMessages.Headline(r), said = RoadExtensionMessages.Said(r, everyWayTried: false, headed: true);
            Assert.InRange(head.Length, 1, RoadExtensionMessages.HeadlineAtMost);
            Assert.True(Lines(head, SurveyPanel.BodySize) == 1, head);
            Assert.True(char.IsUpper(head[0]) && head.Substring(1) == head.Substring(1).ToLowerInvariant() || r.Code == RoadExtensionRefusalCode.CraftingStationRequired, head);
            Assert.DoesNotContain(head, said, StringComparison.OrdinalIgnoreCase);
            Assert.True(said.Length > 0 && !char.IsLower(said[0]) && said.EndsWith("."), said);
        }
        // Each sentence under it stands by itself: it opens with who or what it is of, or with what to do.
        var opens = new Regex(@"^(The|This|That|It|They|There|A|An|Another|Every|No|You|Your|Players|Roads|Requires|Too close to|Missing materials:|Start|Lead|Keep|Build|Set|Go|Place|Try|Add|Step|Scouting)\b?");
        foreach (float away in new[] { 0f, 35f, 200f })
            foreach (RoadExtensionRefusal r in Refusals(away).Concat(new[] { RoadExtensionMessages.TooSteep(me, null), RoadExtensionMessages.EarthworkTooDeep(me, null),
                RoadExtensionMessages.CannotConnectToNetwork(0f, me, null), RoadExtensionMessages.CannotConnectToNetwork(0f, me, near), RoadExtensionMessages.ProtectedLandmark(me, null) }))
                foreach (string sentence in Regex.Split(RoadExtensionMessages.Said(r, everyWayTried: true, headed: true), @"(?<=[.])\s+").Where(s => s.Length > 0))
                    Assert.True(opens.IsMatch(sentence), $"{RoadExtensionMessages.Headline(r)}: {sentence}");
        Assert.InRange(RoadExtensionMessages.StakesTooCloseHeadline.Length, 1, RoadExtensionMessages.HeadlineAtMost);
        string Shown(RoadExtensionRefusal r) => RoadExtensionMessages.Headline(r) + ": " + RoadExtensionMessages.Said(r, everyWayTried: false, headed: true);
        Assert.Equal("Road too long: It would be 369 m, and the longest allowed is 350 m. Build it in parts.", Shown(RoadExtensionMessages.ExceedsMaxLength(369f, 350f, near)));
        Assert.Equal("Too steep: The slope is 30 m N, at the red light. Lead the road around it.", Shown(RoadExtensionMessages.TooSteep(me, near)));
        Assert.Equal("Too steep: Lead the road around the slope.", Shown(RoadExtensionMessages.TooSteep(me, null)));
        Assert.Equal("Water too wide: It is 120 m across, and 100 m is the most. Go around it, or cross where it is narrower.", Shown(RoadExtensionMessages.WaterOrBridgeLimit(120f, 100f, me, null)));
        Assert.StartsWith("No place for a bridge: ", Shown(RoadExtensionMessages.WaterOrBridgeLimit(0f, 100f, me, near)));
        Assert.StartsWith("Too close to the river: ", Shown(RoadExtensionMessages.TranslatePlannerRefusal(PlannerRefusalKind.FillsARiver, near, me)));
        Assert.Equal("No Stonecutter nearby", RoadExtensionMessages.NoStationNear("piece_stonecutter"));
        Assert.Equal("No workplace nearby", RoadExtensionMessages.NoStationNear("piece_a_table_of_many_wonders"));
        // Where no headline stands over it, the message says it all.
        Assert.Equal("This road is 369 m long, and the longest allowed is 350 m. Build it in parts.",
            RoadExtensionMessages.Said(RoadExtensionMessages.ExceedsMaxLength(369f, 350f, near), everyWayTried: false, headed: false));
    }

    /// <summary>What a server refuses is headed and told on the player's panel as where it was refused.</summary>
    [Fact]
    public void ARefusalOfTheServersIsSaidAsItWasRefused()
    {
        foreach (RoadExtensionRefusal r in Refusals(0f).Concat(Refusals(35f)).Concat(Refusals(200f)))
        {
            RoadExtensionRefusal read = PlayerRoadCommitResponse.Deserialize(PlayerRoadCommitResponse.Refused(r, 7).Serialize()).Refusal;
            Assert.Equal(r, read);
            Assert.Equal(RoadExtensionMessages.Headline(r), RoadExtensionMessages.Headline(read));
            foreach (bool headed in new[] { false, true })
                Assert.Equal(RoadExtensionMessages.Said(r, true, headed), RoadExtensionMessages.Said(read, true, headed));
        }
    }

    /// <summary>The box is fitted as something in it is another and the frame after, and left alone while nothing is.</summary>
    [Fact]
    public void TheBoxIsFittedOnlyAsSomethingInItChanges()
    {
        object lines = new(), others = new();
        var fitted = new SurveyPanel.Fitted();
        var now = (lines, size: new Vector2(Wide, High), title: "Mark Road", description: "A road", heading: (string?)null, body: (string?)"The way is clear", controls: "[LMB]");
        bool Due() => fitted.Due(now.lines, now.size, now.title, now.description, now.heading, now.body, now.controls);
        void FittedTwice(string what)
        {
            Assert.True(Due(), what);
            Assert.True(Due(), what);
            for (int frame = 0; frame < 5; frame++) Assert.False(Due(), what);
        }
        FittedTwice("first");
        // Written afresh each frame with the same words.
        now.body = new string("The way is clear".ToCharArray());
        Assert.False(Due());
        now.size.y += 20f; FittedTwice("size");
        now.title = "Hoe"; FittedTwice("title");
        now.description = "Cannot Place"; FittedTwice("description");
        now.heading = "Mark Road"; FittedTwice("heading");
        now.body = null; FittedTwice("body");
        now.controls = "[RT]"; FittedTwice("controls");
        now.lines = others; FittedTwice("lines");
        fitted.Forget(); FittedTwice("forgotten");
    }
}
