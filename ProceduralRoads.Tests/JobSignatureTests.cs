using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// One implementation per job (docs/OWNERS.md, Jobs): a job's code signature (the piece kind it lays, the function it calls to
/// decide, the formula it writes) may appear only in its one implementation. This scans the mod's code (comments and strings
/// removed, as <see cref="OwnerLiteralTests"/> does) for each signature: outside the implementation every hit must be listed in
/// the job's allow-list: the implementation itself, a caller that asks it for its verdict, another job's own implementation, or a
/// known duplicate with the follow-up that removes it. A new hit fails here: route it through the job's implementation.
/// A token scan finds a copy that is written; <see cref="WalkOntoKindTests"/> finds a kind the job never reaches.
/// </summary>
public class JobSignatureTests
{
    /// <summary>A hit outside the job's implementation: <paramref name="FollowUp"/> names the follow-up that removes it; "owner"
    /// for the implementation itself, "calls the owner" for a caller that asks the implementation for its verdict (not a copy of it).
    /// <paramref name="Incoming"/>: written on a branch not yet merged here, so it may match nothing yet.</summary>
    internal sealed record Entry(string File, string Line, string FollowUp, string Reason, bool Incoming = false);

    internal sealed record Job(string Name, Regex Signature, Entry[] Allowed);

    private static Entry Owner(string file, string line, string reason) => new(file, line, "owner", reason);
    private const string CallsOwner = "calls the owner";
    /// <summary>A caller of the job's one implementation (it asks the owner for its verdict, it copies nothing): kept for good.</summary>
    private static Entry Caller(string file, string line, string reason) => new(file, line, CallsOwner, reason);
    /// <summary>A hit that is another job's own implementation (its own docs/OWNERS.md Jobs row), matching this job's signature only by
    /// its form: kept for good.</summary>
    private const string OwnJob = "its own job";

    internal static readonly Job[] Jobs =
    {
        new("Lay a stair piece (one stair layer: StairLayout's rows)",
            new Regex(@"\bKind\s*=\s*StructurePieceKind\.(?:Stair|StairStep)\b|\bP\(StructurePieceKind\.(?:Stair|StairStep)\b|\b(?:LayEndStairs|EmitSteps)\s*\(", RegexOptions.Compiled),
            Array.Empty<Entry>()),
        new("Decide walking by terrain contact (SupportGraph.Against is support and burial only)",
            new Regex(@"\bAgainst\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/SupportGraph.cs", "public static Terrain Against(float lowest, float highest, float bottom, float top)", "the one contact verdict"),
                Owner("Roads/SupportGraph.cs", "internal static Terrain Against(in Part box,", "the contact verdict for a sloped box"),
                Owner("Roads/SupportGraph.cs", "Terrain t = Against(part.Grown(Reach), vertex, skipUnknown)", "the owner's own parts"),
                Owner("Roads/SupportGraph.cs", "return Against(lowest, highest, piece.Min.y, piece.Max.y)", "the owner's own piece overload"),
                Caller("Roads/BridgeLayout.cs", "SupportGraph.Against(ground, ground, topHeight, topHeight)", "EmitColumn: a post's foot on the ground (support)"),
                Caller("Roads/BridgeLayout.cs", "SupportGraph.Against(ground, ground, top - segment, top - segment)", "EmitColumn: each post segment on the ground (support)"),
                Caller("Roads/BuriedPieces.cs", "if (SupportGraph.Against(h, h, bottom, top) != SupportGraph.Terrain.Under) return false", "burial: a piece wholly in the ground"),
                Caller("Roads/BuriedPieces.cs", "return SupportGraph.Against(lowest, highest, bottom, top) == SupportGraph.Terrain.Under", "burial: a piece wholly in the ground"),
                Caller("Roads/DvergrViaduct.cs", "return SupportGraph.Against(highest, highest, underside, underside)", "a viaduct module's floors carried by the ground (support)"),
                Caller("Roads/StairSupport.cs", "if (SupportGraph.Against(g, g, bottom, bottom) is SupportGraph.Terrain.Meets", "a staircase support's foot on the ground (support)"),
            }),
        new("Write a stair's cut (one cutter: StairLayout's cuts)",
            new Regex(@"\b[Cc]uts\.Add\(\s*new\s+Vector3\(|\bAddStepCuts\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairLayout.Cuts.cs", "cuts.Add(new Vector3(p.x, target, p.y))", "the stair cutter's points"),
                Owner("Roads/StairLayout.Feet.cs", "cuts.Add(new Vector3(p.x, target, p.y))", "a foot's cuts, the same cutter"),
                Owner("Roads/StairLayout.Shape.cs", "plan.Cuts.Add(new Vector3(p.x, target, p.y))", "a staircase's shape cuts, the same cutter"),
                new("Roads/BridgeStructures.cs", "cuts.Add(new Vector3(at.x, end.Height - down, at.y))", OwnJob, "GroundUnderDeck: the ground under a deck, its own job, not a stair's walk"),
            }),
        new("Round a height to whole stairs (StairLayout.WholeStairs)",
            new Regex(@"\b(?:Round|Ceil|Floor)ToInt\([^;]*/\s*(?:StairLayout\.)?PieceRise\b", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairLayout.Feet.cs", "RiseRounding.Up => Mathf.CeilToInt(height / PieceRise - RiseSlack)", "WholeStairs, up"),
                Owner("Roads/StairLayout.Feet.cs", "RiseRounding.Down => Mathf.FloorToInt(height / PieceRise + RiseSlack)", "WholeStairs, down"),
                Owner("Roads/StairLayout.Feet.cs", "_ => Mathf.RoundToInt(height / PieceRise)", "WholeStairs, nearest"),
            }),
        new("Is this piece walked on (StairPiece.Walked, StructurePiece.Walked)",
            // The job asks of a piece alone; a question that also takes a deck's height (DvergrViaduct.Walked:
            // a viaduct deck's walked course, judged against the deck) is the deck's own, not whether a piece is walked on.
            new Regex(@"\bbool\s+(?:Is)?Walked\s*\(\s*(?:StairPiece|StructurePiece|StructurePieceKind)\s+\w+\s*\)", RegexOptions.Compiled),
            Array.Empty<Entry>()),
        new("Finish a stair's end where a road or a Location meets it (StairLayout.FinishTop, FinishFoot, AddTopFloor; the table's carry row CarryRoadOntoStairs)",
            new Regex(@"\b(?:FinishFoot|FinishTop|AddTopFloor|AddLocationFloor|CarryRoadOntoStairs|TrimEndFloors|FinishRoadTop)\s*\(|\bLocationMeet\s*=(?!=)", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairLayout.Feet.cs", "public static FootFinish FinishFoot(StairPlan plan,", "the foot's finish table"),
                Owner("Roads/StairLayout.Tops.cs", "public static TopFinish FinishTop(StairPlan plan,", "the top's finish table"),
                Owner("Roads/StairLayout.Tops.cs", "public static (int pieces, int clearances) AddTopFloor(StairPlan plan,", "a top's floor"),
                Owner("Roads/StairLayout.Tops.cs", "if (AddTopFloor(plan, ground, width).pieces == 0 || !fits(plan))", "FinishTop's floor"),
                Owner("Roads/StairLayout.Tops.cs", "if (AddTopFloor(plan, ground, width).pieces == 0", "FinishTop's floor in a stair down's case"),
                Owner("Roads/StairLayout.Tops.cs", "AddTopFloor(plan, ground, width, square: true).pieces > 0", "FinishTop's square end floor"),
                Owner("Roads/StairLayout.Tops.cs", "AddTopFloor(plan, ground, width, StairEnds.FloorEdge.Front).pieces > 0", "FinishTop's floor before a stair down"),
                Owner("Roads/StairLayout.Tops.cs", "return AddTopFloor(plan, ground, width).pieces > 0", "FinishTop's step back's floor"),
                Owner("Roads/RoadStairRuns.Feet.cs", "StairLayout.FootFinish finish = StairLayout.FinishFoot(plan, ground, Width,", "a foot with no road past it (FinishFootOntoNothing)"),
                Owner("Roads/RoadStairRuns.Feet.cs", "StairLayout.FootFinish finish = StairLayout.FinishFoot(plan, ground, WidthOf(plan), fits,", "a foot coming down onto a Location (FinishLocationFoot)"),
                Owner("Roads/RoadStairRuns.PlacedLocations.cs", "plan.LocationMeet = FinishLocationFoot(plan, ground,", "an approach's foot on its Location, through the one foot owner"),
                Owner("Roads/RoadStairRuns.PlacedLocations.cs", "StairLayout.TopFinish finish = StairLayout.FinishTop(plan, ground, width, StairCover.ApproachRefusal,", "an approach's top on its Location (FinishApproachTop)"),
                Owner("Roads/RoadStairRuns.Tops.cs", "StairLayout.TopFinish finish = StairLayout.FinishTop(plan, ground, Width, StairCover.RoadStaircase,", "a road staircase's top's case rows (FinishRoadTop)"),
                Owner("Roads/RoadStairRuns.Tops.cs", "internal static bool FinishRoadTop(ref StairPlan plan,", "the finisher of a top its road meets: the table's head rows, then FinishTop's"),
                Owner("Roads/RoadStairRuns.Tops.cs", "FinishRoadTop(ref plan, path, next, ground, null, met, finish: true,", "tests' entry to a road top's finish (TopOntoSurface), no carry row"),
                Owner("Roads/RoadStairRuns.cs", "topMoved = FinishRoadTop(ref plan, path,", "a road staircase's top, every row of the table"),
                Owner("Roads/RoadStairRuns.EndFloors.cs", "internal static StairPlan CarryRoadOntoStairs(StairPlan plan,", "the table's carry row (StairLayout.Try.Carry)"),
                Owner("Roads/RoadStairRuns.EndFloors.cs", "if (StairLayout.TrimEndFloors(plan, atTop, TopLandings, Width) is not StairPlan trimmed)", "the carry row's trim"),
                Owner("Roads/StairLayout.Feet.cs", "public static StairPlan? TrimEndFloors(StairPlan plan,", "the end floors the carry row takes off"),
                Owner("Roads/RoadStairRuns.cs", "plan = CarryRoadOntoStairs(plan, path, start, to, foot: true, top: false,", "a road staircase's foot: the carry row"),
                Owner("Roads/RoadStairRuns.cs", "? p => CarryRoadOntoStairs(p, path, start, to, foot: false, top: true,", "a road staircase's top: the carry row, run by FinishRoadTop"),
            }),
        new("Snap a heading to the hammer's step (StairLayout.SnapHeading)",
            new Regex(@"\bRound\([^;]*/\s*(?:\w+\.)?(?:PlaceableHeadingStep|HeadingStep)\)\s*\*", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairLayout.cs", "public static float SnapHeading(float degrees) => Wrap(Mathf.Round(degrees / HeadingStep) * HeadingStep)", "the one snap"),
            }),
        new("Round a bend in a road's line (RoadSwitchbacks.Shape)",
            new Regex(@"\b(?:CatmullRom|SplinePath|Bezier\w*|Chaikin\w*)\s*\(|\bstatic\s+bool\s+Shape\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/RoadSwitchbacks.cs", "public static bool Shape(List<Vector2> input, float width,", "the one bend owner: every bend of a road's line, inside a piece, at a seam, at a door"),
            }),
        new("Clear rock for a walk (the two producers: StairStructures, BridgeStructures)",
            new Regex(@"\bnew\s+StructureClearance\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairStructures.cs", "clearances.Add(new StructureClearance(box.Centre, box.Half, box.YawDegrees, box.Surface", "a staircase's clearances"),
                Owner("Roads/BridgeStructures.cs", "clearances.Add(new StructureClearance(new Vector3(middle.x, (bottom + top) / 2f, middle.y)", "a bridge's clearances (its deck's own box)"),
            }),
        new("Judge a staircase's level run against a rest (StairEnds.LevelRuns, by the rule StairLayout.PastARest)",
            // The rule asked with a level run's counts. MostBeside, a row judge on row centres, is guarded too: it passes a run the
            // final check refuses.
            new Regex(@"(?<![\w.])(?:StairLayout\.)?PastARest\s*\(|\bMostBeside\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Owner("Roads/StairLayout.cs", "internal static bool PastARest(int rows, int beside, float low, float endA, float endB, int? restFloors = null)", "the rule a level run is judged by"),
                Owner("Roads/StairEnds.cs", "internal bool IsPastARest(int? restFloors) => StairLayout.PastARest(Rows, Beside, Low, EndA, EndB, restFloors)", "the judge's verdict on a level run it read"),
                Caller("Roads/StairLayout.cs", "if (!ended) return PastARest(node.Floors, node.BesideMost, node.RunLow, node.RunGround, node.RunGround, route.RestFloors)",
                    "the layout search's bound on a run still being laid (no end brings it back within a rest); an ended run asks StairEnds.LevelRuns"),
            }),
        new("Judge the trench or ridge a road or a staircase's walk builds (RoadRidges.Find; a staircase's walk through RoadRidges.OnAWalk)",
            // The one judge of a trench and a ridge, its direction a parameter: a stair's walk, its search's rows and an
            // end way's steps (StructureEnds.StepsCutFits) alike ask RoadRidges.OnAWalk.
            new Regex(@"\bRoadRidges\.(?:Find|FindLazy|OnAWalk|Built|BuiltKind|Across|KindOf)\s*\(", RegexOptions.Compiled),
            new Entry[]
            {
                Caller("Roads/RoadNetworkGenerator.cs", "return RoadRidges.FindLazy(line, GroundBeforeRoads(GenerationWorld), BiomeAt, () => ViaductEnds(crossings, rules), joined, rules)",
                    "a road's trenches and ridges as generation judges them (RoadNetworkGenerator.Ridges)"),
                Caller("Roads/RoadStairRuns.Feet.cs", "List<RoadRidges.Stretch> found = RoadRidges.Find(near, nearHeights, ground, FootRidgeLength, FootRidge, built: true, trenchDepth: trench)",
                    "the road to a staircase's foot, by the foot's own length and depth (RoadStairRuns.RidgeToFoot)"),
                Caller("Roads/StairLayout.Ridges.cs", "RoadRidges.Kind? found = may ? RoadRidges.OnAWalk(w.Points, w.Along, w.Count, slab, w.ReadingIndices, ground, RoadRules.OfNetwork, BiomeAt, ridges, first, start) : null",
                    "a staircase's walk in its search (StairLayout.RidgeOnItsWalk), its rows' readings kept in NodePool's slab (RoadRidges.Reading)"),
                Caller("Roads/StairLayout.Ridges.cs", "RoadRidges.Stretch? fresh = RoadRidges.OnAWalk(walk, heights, p => ground(p.x, p.y), RoadRules.OfNetwork, BiomeAt, ridges, own.Contains)",
                    "tests only: the same walk read afresh, to compare with the kept readings' verdict"),
                Caller("Roads/StructureEnds.cs", "if (RoadRidges.OnAWalk(road, heights, earth, rules, RoadNetworkGenerator.BiomeAt, ridges: false, cut.Contains) == null) return null",
                    "an end way's steps and landing before its flight is laid (StructureEnds.StepsCutFits), trenches only"),
            }),
    };

    /// <summary>The mod's sources as code (comments and strings blanked, OwnerLiteralTests.Code), split into lines, in file order:
    /// read once per test run and shared by every scan of the owner guards (JobSignatureTests, WalkOwnerTests).</summary>
    private static readonly Lazy<List<(string rel, string[] lines)>> s_code = new(() =>
    {
        string root = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        Assert.True(files.Length > 50, $"only {files.Length} source files under {root}");
        return files.OrderBy(f => f, StringComparer.Ordinal)
            .Select(file => (file.Substring(root.Length).TrimStart('/', '\\').Replace('\\', '/'), OwnerLiteralTests.Code(File.ReadAllText(file)).Split('\n')))
            .ToList();
    });

    /// <summary>Every line of the mod's code <paramref name="pattern"/> matches: its file (under ProceduralRoads/Src), line and text.</summary>
    internal static List<(string file, int line, string text)> Lines(Regex pattern)
    {
        var hits = new List<(string, int, string)>();
        foreach (var (rel, lines) in s_code.Value)
            for (int i = 0; i < lines.Length; i++)
                if (pattern.IsMatch(lines[i])) hits.Add((rel, i + 1, lines[i].Trim()));
        return hits;
    }

    private static bool Matches(Entry a, (string file, int line, string text) h) => a.File == h.file && h.text.Contains(a.Line);

    public static IEnumerable<object[]> JobNames() => Jobs.Select(j => new object[] { j.Name });

    private static Job Named(string name) => Jobs.Single(j => j.Name == name);

    [Theory]
    [MemberData(nameof(JobNames))]
    public void AJobsSignatureAppearsOnlyInItsImplementation(string name)
    {
        Job job = Named(name);
        var unlisted = Lines(job.Signature).Where(h => !job.Allowed.Any(a => Matches(a, h))).Select(h => $"{h.file}:{h.line}: {h.text}").ToList();
        Assert.True(unlisted.Count == 0,
            $"The job \"{job.Name}\" is done outside its one implementation (docs/OWNERS.md, Jobs). Route it through the implementation;\n"
            + "a duplicate is a finding, never a new allow-list entry:\n" + string.Join("\n", unlisted));
    }

    [Theory]
    [MemberData(nameof(JobNames))]
    public void EveryAllowedEntryStillMatchesAndNamesItsFollowUp(string name)
    {
        Job job = Named(name);
        var hits = Lines(job.Signature);
        var stale = job.Allowed.Where(a => !a.Incoming && !hits.Any(h => Matches(a, h))).Select(a => $"{a.File}: {a.Line}").ToList();
        Assert.True(stale.Count == 0, $"These allow-list entries of \"{job.Name}\" match nothing now (removed or moved: delete them):\n" + string.Join("\n", stale));
        foreach (Entry a in job.Allowed)
        {
            Assert.True(a.Reason.Length > 10, $"{a.File}: {a.Line}: an entry needs its reason");
            Assert.False(string.IsNullOrWhiteSpace(a.FollowUp), $"{a.File}: {a.Line}: an entry names the follow-up that removes it");
        }
    }
}
