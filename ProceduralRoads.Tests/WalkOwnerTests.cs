using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Every height a player walks between a road (or a shared landing) and a staircase, floor, structure end or walkable block
/// is judged by one owner, StairLayout.Walkable (docs/OWNERS.md), so a bug in it is fixed in one place. This scans the mod's
/// code (comments and strings removed, as OwnerLiteralTests does) for every reader of the walker's step, StairLayout.StepUp:
/// outside the owner each one must be listed in <see cref="Allowed"/> with the reason it is not a walk between two heights (a
/// rock layer, a ground change); a one-sided band reads StairLayout.WithinStepOver or WithinStepUnder. A new inline step comparison fails here: call Walkable instead. The step's old
/// aliases (StructureEnds.StepTolerance, RoadEndRing.LevelWithRoad) must not come back.
/// </summary>
public class WalkOwnerTests
{
    private sealed record Entry(string File, string Line, string Reason);

    private static readonly Regex StepRead = new(@"\bStepUp\b", RegexOptions.Compiled);
    private static readonly Regex Aliases = new(@"\b(?:StepTolerance|LevelWithRoad|Reachable)\b", RegexOptions.Compiled);

    private static readonly Entry[] Allowed =
    {
        // ---- The owner ----
        new("Roads/StairLayout.cs", "public const float StepUp = 0.2f;", "the walker's step"),
        new("Roads/StairLayout.cs", "Step => t_onTheFinishedGround ? FinishedStepUp : StepUp", "the scope's step: planned to StepUp, judged on the finished ground to FinishedStepUp; read by Walkable, WithinStepOver/Under and PastStep alike"),

        // ---- Not a walk between two heights ----
        new("Roads/RockClearances.cs", "highest + StairLayout.StepUp", "the rock layer over the treads a lump on them is in: a height, not a walk or a band"),
        new("Roads/RoadRockPolicy.cs", "DeckHeadroom = ClearanceHeight + StairLayout.StepUp", "the clear height over a deck level, which takes in floors up to a step above it: a height, not a walk or a band"),
    };

    private static List<(string file, int line, string text)> Lines(Regex pattern) => JobSignatureTests.Lines(pattern);

    [Fact]
    public void EveryStepAPlayerWalksIsReadByTheOneOwner()
    {
        var unlisted = Lines(StepRead).Where(h => !Allowed.Any(a => a.File == h.file && h.text.Contains(a.Line)))
            .Select(h => $"{h.file}:{h.line}: {h.text}").ToList();
        Assert.True(unlisted.Count == 0,
            "StairLayout.StepUp is read outside its owner. Where a player walks between two heights, call StairLayout.Walkable. If this\n"
            + "is a one-sided band, call StairLayout.WithinStepOver or WithinStepUnder; if it is another fact (a margin, a layer), add it to Allowed in WalkOwnerTests with the reason:\n" + string.Join("\n", unlisted));
    }

    [Fact]
    public void EveryAllowedStepReaderStillExists()
    {
        var hits = Lines(StepRead);
        var stale = Allowed.Where(a => !hits.Any(h => a.File == h.file && h.text.Contains(a.Line))).Select(a => $"{a.File}: {a.Line}").ToList();
        Assert.True(stale.Count == 0, "These WalkOwnerTests.Allowed entries match nothing now (fixed or moved: remove them):\n" + string.Join("\n", stale));
        Assert.True(Allowed.All(a => a.Reason.Length > 10), "Every Allowed entry needs its reason");
    }

    /// <summary>A stair is sunk in one place (StairLayout.SunkStair: through SinkStep for a staircase's own sunk step and the
    /// stair StairLayout.FootToRoad sinks where a foot stands over the road it meets, and for the stair StairLayout.ClipTops
    /// sinks into a top floor a clip stands over): no other code marks a piece sunk.</summary>
    [Fact]
    public void AStairIsSunkUnderAFootInOnePlace()
    {
        var sinks = Lines(new Regex(@"\.Sunk\s*=\s*true", RegexOptions.Compiled)).ToList();
        Assert.True(sinks.Count == 1 && sinks[0].file == "Roads/StairLayout.Feet.cs",
            "A piece is marked sunk outside StairLayout.SunkStair:\n" + string.Join("\n", sinks.Select(h => $"{h.file}:{h.line}: {h.text}")));
    }

    /// <summary>A one-sided step band is the step exactly (StairLayout.WithinStepOver, WithinStepUnder): the float thousandth of the
    /// two-sided walk test (Walkable) is not in it. The one-sided bands before the fold never had it; with it a world check lost a staircase
    /// (its foot landed a stair higher, no edge stepping off), so a height 0.2005 m over is walkable but not within the band.</summary>
    [Fact]
    public void AOneSidedBandIsTheStepExactly()
    {
        Assert.True(StairLayout.Walkable(0.2005f, 0f));
        Assert.False(StairLayout.WithinStepOver(0.2005f, 0f));
        Assert.False(StairLayout.WithinStepUnder(0f, 0.2005f));
        foreach (float d in new[] { -5f, -0.2f, -0.1f, 0f, 0.1f, 0.2f })
        {
            Assert.True(StairLayout.WithinStepOver(d, 0f));
            Assert.Equal(StairLayout.WithinStepOver(d, 0f), StairLayout.WithinStepUnder(0f, d));
        }
        Assert.False(StairLayout.WithinStepOver(float.NaN, 0f));
        Assert.True(StairLayout.WithinStepOver(-5f, 0f));
        Assert.False(StairLayout.WithinStepUnder(-5f, 0f));
    }

    /// <summary>Every step judge reads one scoped step (StairLayout.Step): the two-sided walk test, both one-sided bands and the
    /// miss score are planned to StepUp and, inside StairLayout.OnTheFinishedGround, judged to FinishedStepUp alike, so a foot
    /// the finished ground's walk test accepts is not called sunk by a band still at the planned step.</summary>
    [Fact]
    public void EveryStepJudgeReadsTheScopedStep()
    {
        float flexed = (StairLayout.StepUp + StairLayout.FinishedStepUp) / 2f;
        Assert.False(StairLayout.Walkable(flexed, 0f));
        Assert.False(StairLayout.WithinStepOver(flexed, 0f));
        Assert.False(StairLayout.WithinStepUnder(0f, flexed));
        Assert.True(StairLayout.PastStep(flexed, 0f) > 0f);
        using (StairLayout.OnTheFinishedGround())
        {
            Assert.True(StairLayout.Walkable(flexed, 0f));
            Assert.True(StairLayout.WithinStepOver(flexed, 0f));
            Assert.True(StairLayout.WithinStepUnder(0f, flexed));
            Assert.True(StairLayout.PastStep(flexed, 0f) < 0f);
            Assert.Equal(0f, StairLayout.PastStep(StairLayout.FinishedStepUp, 0f));
            Assert.True(StairLayout.WithinStepOver(StairLayout.FinishedStepUp, 0f));
            Assert.False(StairLayout.WithinStepOver(StairLayout.FinishedStepUp + 0.0005f, 0f));
            Assert.True(StairLayout.Walkable(StairLayout.FinishedStepUp + 0.0005f, 0f));
        }
        Assert.False(StairLayout.WithinStepOver(flexed, 0f));
        Assert.Equal(0f, StairLayout.PastStep(StairLayout.StepUp, 0f));
    }

    /// <summary>A road moves a placed Location's own piece's ground when the piece's ground and its moved ground are not walkable
    /// (PlannedGround.Moved reads StairLayout.Walkable, the one owner, not its own comparison with the step).</summary>
    [Fact]
    public void ALocationPiecesGroundMovesByTheWalkOwner()
    {
        string src = OwnerLiteralTests.Code(File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "RoadNetworkGenerator.cs")));
        Assert.Contains("? !StairLayout.Walkable(rise, 0f)", src);
    }

    /// <summary>"Is this piece walked on" has one answer for a planned and a laid staircase piece (StairPiece.Walked,
    /// StructurePiece.Walked): a stair, a floor or a turn's filler; a support and a sunk stair are not.</summary>
    [Fact]
    public void AWalkedPieceIsAStairAFloorOrAFillerAndNotSunk()
    {
        foreach (StairPieceKind k in Enum.GetValues(typeof(StairPieceKind)))
        {
            bool walked = k is StairPieceKind.Stair or StairPieceKind.Landing or StairPieceKind.Filler;
            Assert.Equal(walked, new StairPiece { Kind = k }.Walked);
            Assert.False(new StairPiece { Kind = k, Sunk = true }.Walked);
        }
        foreach (StructurePieceKind k in Enum.GetValues(typeof(StructurePieceKind)))
            Assert.Equal(k is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller,
                new StructurePiece { Kind = k }.Walked);
    }

    [Fact]
    public void TheStepHasOneName()
    {
        var aliases = Lines(Aliases).Select(h => $"{h.file}:{h.line}: {h.text}").ToList();
        Assert.True(aliases.Count == 0, "An alias of the walker's step is back; read StairLayout.Walkable:\n" + string.Join("\n", aliases));
    }
}
