using System;
using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A debug gallery's piece tables (road_stairgallery capture): a hand's corrections come back as a diff against what
/// the kit laid, and a table reads back what it wrote.</summary>
public class RailingCatalogueTests
{
    [Fact]
    public void AHandsCorrectionsComeBackAsKeptRemovedAddedAndMoved()
    {
        var join = new Vector3(10f, 40f, 20f);
        RailingCatalogue.Placed P(string prefab, float x, float z, float yaw, bool laid = true) => new(prefab, new Vector3(x, 40f, z), yaw, 0f, 0f, laid);
        var laid = new List<RailingCatalogue.Placed>
        {
            P("wood_pole", 9f, 19f, 0f), P("wood_pole", 11f, 19f, 0f), P("wood_beam", 10f, 19f, 90f), P("wood_beam_1", 12f, 21f, 0f),
        };
        var now = new List<RailingCatalogue.Placed>
        {
            P("wood_pole", 9.01f, 19f, 90f),                 // a post a quarter turn round is the same post
            P("wood_beam", 10f, 19f, 270f),                  // a level rail a half turn round too
            P("wood_pole", 11.5f, 19.2f, 0f, laid: false),   // moved
            P("wood_beam_26", 14f, 22f, 45f, laid: false),   // added
        };
        List<string> diff = RailingCatalogue.Diff(laid, now, join, out var counts);
        Assert.Equal((2, 1, 1, 1), counts);
        Assert.Contains(diff, l => l.StartsWith("removed\twood_beam_1", StringComparison.Ordinal));
        Assert.Contains(diff, l => l.StartsWith("added\twood_beam_26", StringComparison.Ordinal) && l.Contains("local (4.000, 0.000, 2.000)"));
        Assert.Contains(diff, l => l.StartsWith("moved\twood_pole at (11.000", StringComparison.Ordinal));
        // The tables read back what they wrote.
        RailingCatalogue.Placed back = RailingCatalogue.Parse(RailingCatalogue.Row(now[3], join))!.Value;
        Assert.Equal(("wood_beam_26", false), (back.Prefab, back.Laid));
        Assert.True(Vector3.Distance(back.At, now[3].At) < 0.001f);
        Assert.Null(RailingCatalogue.Parse(RailingCatalogue.Header));
    }
}
