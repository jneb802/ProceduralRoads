using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// What <c>Route.WedgeAllowed</c> (the search's read of a turn's fillers against a structure's
/// bodies), <c>AddWedge</c> (the fillers the plan stores, each one's walking box) and the keep-out do at 4 m. One could read
/// <c>WedgeAllowed</c> as stricter than the stored walk at 4 m (rails clear of a 4 m staircase's walk
/// still change the layout its search lays, RailingsMayStillCrossBodies). These pin what is true: both read the same fillers in the
/// same boxes, the search refuses nothing of the layout it first laid that the stored walk allows, and the layout moves because
/// the search reacts to the alternatives it is refused, not because a turn is judged by more pieces than it lays.
/// </summary>
public sealed class WedgeKeepOutWidthTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public WedgeKeepOutWidthTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        StairLayout.KeptOut = null;
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static float Ramp(float x, float z) => 40f + 0.6f * Mathf.Clamp(z, 0f, 30f);

    private sealed class RampWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Ramp(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 93;
    }

    private static readonly Vector2 Foot = new(0f, 0f), Top = new(0f, 26f);

    private static StairPlan Up(float width, StairKeepOut? keepOut)
    {
        StairKeepOut? was = StairLayout.KeptOut;
        StairLayout.KeptOut = keepOut;
        try { return StairLayout.Build(Foot, Top, Ramp, width: width); }
        finally { StairLayout.KeptOut = was; }
    }

    private static List<string> Laid(StairPlan plan) =>
        plan.Pieces.Select(p => FormattableString.Invariant($"{p.Kind} {p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}")).ToList();

    /// <summary>The bodies of a staircase's railings that stand clear of its own walk (the stored walk meets none),
    /// one 0.1 m box each.</summary>
    private static List<StairKeepOut.Box> RailsClearOfTheWalk(StairPlan plan, float width)
    {
        StairRun run = StairRun.FromPlan(Foot, Top, width, plan, StairKit.Stone);
        var walking = run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
        List<StructurePiece> rails = StairRailing.Lay(StairKit.Stone, walking, run.Ends, (x, z) => Ramp(x, z), width: run.Width);
        return rails.Select(p => new StairKeepOut.Box(new Vector2(p.Position.x, p.Position.z), new Vector2(1f, 0f), 0.05f, 0.05f, p.Position.y - 0.05f, p.Position.y + 0.05f))
            .Where(b => new StairKeepOut(new[] { b }).CountMet(plan.Clearances) == 0)
            .ToList();
    }

    /// <summary>(1) Search and store read one set of fillers. The search reads <c>StairFiller.Around</c> (WedgeAllowed), AddWedge
    /// lays <c>StairFiller.Choose</c>, the same answer moved to the pivot; and at 4 m (a row, more than one lane) the corner is
    /// already whole whichever way it is asked (<c>wholeCorner</c> changes nothing), so the side-turn reading changes 2 m alone.</summary>
    [Theory]
    [InlineData(4f)]
    public void AtAWideWidthTheSearchesWedgeIsTheWedgeAddWedgeLaysWholeCornerOrNot(float width)
    {
        Assert.True(StairLayout.IsRow(width));
        int compared = 0;
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
            for (float heading = 0f; heading < 90f; heading += 45f)
                for (int turn = -3; turn <= 3; turn++)
                    foreach (bool offFloor in new[] { false, true })
                    {
                        if (turn == 0) continue;
                        FillerPiece[] search = StairFiller.Around(heading, turn, width, offFloor, kit.Fillers, wholeCorner: false);
                        FillerPiece[] whole = StairFiller.Around(heading, turn, width, offFloor, kit.Fillers, wholeCorner: true);
                        Assert.Equal(search.Length, whole.Length);
                        for (int i = 0; i < search.Length; i++) Assert.Equal(search[i], whole[i]);
                        // What AddWedge lays (Choose, at a pivot) is the search's Around moved to it, piece for piece.
                        var pivot = new Vector2(3.25f, -7.5f);
                        List<FillerPiece> laid = StairFiller.Choose(pivot, heading, turn, width, offFloor, kit.Fillers, wholeCorner: false);
                        Assert.Equal(search.Length, laid.Count);
                        for (int i = 0; i < laid.Count; i++) Assert.Equal(StairFiller.At(search[i], pivot), laid[i]);
                        compared++;
                    }
        Assert.True(compared >= 40, $"compared {compared}");
    }

    /// <summary>(2) The same walking box either way: a body the search's read of a filler meets (StairLayout.PieceMeets, as
    /// WedgeAllowed reads it) is met by the box AddWedge stores for it (AddClearance, StairLayout.ClearanceOf, which CountMet reads),
    /// for every filler of a 4 m turn, at the height the plan lays it. No filler is judged by a larger box than it is stored with.</summary>
    [Fact]
    public void AFourMetreFillersSearchBoxIsItsStoredWalkingBox()
    {
        const float height = 43f;
        var pivot = new Vector2(-7.25f, 1.5f);
        int fillers = 0;
        foreach (float heading in new[] { 270f, 292.5f, 315f, 337.5f })
            foreach (int turn in new[] { -3, -2, -1, 1, 2, 3 })
                foreach (FillerPiece filler in StairFiller.Choose(pivot, heading, turn, 4f, false, StairKit.Stone.Fillers))
                {
                    StairClearance stored = StairLayout.ClearanceOf(false, filler.Back, StairLayout.Forward(filler.Heading), filler.Heading, height, filler.Across, filler.Depth, 0);
                    // Bodies on a grid round the filler, 0.1 m boxes at the walking height: the search's verdict and the stored box's agree on each.
                    for (float dx = -3f; dx <= 3f; dx += 0.5f)
                        for (float dz = -3f; dz <= 3f; dz += 0.5f)
                        {
                            var body = new StairKeepOut.Box(new Vector2(stored.Centre.x + dx, stored.Centre.z + dz), new Vector2(1f, 0f), 0.05f, 0.05f, height + 0.2f, height + 0.3f);
                            var keepOut = new StairKeepOut(new[] { body });
                            bool search = StairLayout.PieceMeets(keepOut, false, filler.Back, filler.Heading, height, filler.Across, filler.Depth);
                            bool store = keepOut.CountMet(new[] { stored }) > 0;
                            Assert.True(search == store, $"filler {filler.Prefab} at {filler.Back} heading {filler.Heading}: search {search} store {store} for a body at ({body.Centre.x:F2}, {body.Centre.y:F2})");
                        }
                    fillers++;
                }
        Assert.True(fillers >= 40, $"fillers {fillers}");
    }

    /// <summary>(3) Railings as bodies (RailingsMayStillCrossBodies at 4 m): the rails that stand clear of the walk of a 4 m
    /// climb, each by itself as the only body. Pinned: (a) the effect exists: a rail that meets none of the stored walk (fillers
    /// included) moves the layout the search lays; (b) the layout first laid stays legal against that body, nothing of it is met
    /// (CountMet) and the road's check passes it (RoadStairRuns.Blocked), so the search turned away nothing of it that the stored
    /// walk allows; (c) the layout it lays instead is whole and clear; (d) it is a search effect: more expansions and more turns than
    /// the first, over the same stairs. A wedge read stricter than stored is not the cause (tests 1 and 2: a wedge is read as stored);
    /// the instrumented search refused only alternatives to the first layout (other headings and lower levels), none of its rows or
    /// wedges, so the layout moves through the search's reaction to the alternatives it is refused, not WedgeAllowed.</summary>
    [Fact]
    public void AFourMetreRailClearOfTheWalkMovesTheLayoutThoughTheFirstStaysLegal()
    {
        var world = new RampWorld();
        StairPlan first = Up(4f, null);
        Assert.True(first.Reached, first.Reason);
        List<string> firstLaid = Laid(first);
        List<StairKeepOut.Box> rails = RailsClearOfTheWalk(first, 4f);
        Assert.True(rails.Count >= 20, $"rails clear of the walk: {rails.Count}");

        var moved = new List<(StairKeepOut.Box rail, StairPlan plan)>();
        foreach (StairKeepOut.Box rail in rails)
        {
            var keepOut = new StairKeepOut(new[] { rail });
            // The first layout is legal against this body, by the stored walk and by the road's own check.
            Assert.Equal(0, keepOut.CountMet(first.Clearances));
            Assert.Equal("", RoadStairRuns.Blocked(first, world, out _, TestRecord.Current, ground: Ramp, keepOut: keepOut));
            StairPlan again = Up(4f, keepOut);
            if (!Laid(again).SequenceEqual(firstLaid)) moved.Add((rail, again));
        }

        Assert.NotEmpty(moved);
        foreach ((StairKeepOut.Box rail, StairPlan plan) in moved)
        {
            var keepOut = new StairKeepOut(new[] { rail });
            Assert.True(plan.Reached, plan.Reason);
            Assert.Equal(0, keepOut.CountMet(plan.Clearances));
            Assert.Equal(first.Stairs, plan.Stairs);
            Assert.True(plan.Expansions > first.Expansions, $"expansions {plan.Expansions} vs {first.Expansions}");
            Assert.True(plan.TurnSteps > first.TurnSteps, $"turn steps {plan.TurnSteps} vs {first.TurnSteps}");
        }
    }
}
