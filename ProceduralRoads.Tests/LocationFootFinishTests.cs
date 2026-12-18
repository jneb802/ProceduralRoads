using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase's foot where it comes down onto a Location's ground (an approach laid down from its road onto the Location) is
/// finished by the one foot owner (RoadStairRuns.FinishLocationFoot: StairLayout.FinishFoot's table, judged by the end reader,
/// RoadStairRuns.FootFinished), as a foot with no road past it is; no floor finisher of its own.
/// </summary>
[Collection("StairLayout")]
public class LocationFootFinishTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose() => _scope.Dispose();

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>A fixture's plan as its search laid it (its foot not finished: no StairPlan.Foot, as a descent has none) and the
    /// approach's ground at its whole-metre vertices, the game's mesh between them.</summary>
    private static (StairPlan plan, Vector3 walked, Func<float, float, float> ground) Load(string name)
    {
        var plan = new StairPlan { Reached = true };
        var vertices = new Dictionary<(int, int), float>();
        Vector3 walked = default;
        foreach (string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))
        {
            if (line.StartsWith("#", StringComparison.Ordinal) || line.Trim() == "") continue;
            string[] f = line.Split(',');
            switch (f[0])
            {
                case "plan":
                    plan.StartHeading = F(f[1]);
                    plan.Kit = f[2];
                    plan.Reversed = f[3] == "True";
                    plan.End = new Vector3(F(f[4]), F(f[5]), F(f[6]));
                    plan.EndHeading = F(f[7]);
                    plan.Width = F(f[8]);
                    plan.StartsOnFloor = f[9] == "True";
                    walked = new Vector3(F(f[11]), F(f[12]), F(f[13]));
                    break;
                case "plpiece":
                    plan.Pieces.Add(new StairPiece
                    {
                        Kind = (StairPieceKind)Enum.Parse(typeof(StairPieceKind), f[1]), Prefab = f[2],
                        Position = new Vector3(F(f[3]), F(f[4]), F(f[5])), YawDegrees = F(f[6]), Sunk = f[7] == "True",
                    });
                    break;
                case "cut": plan.Cuts.Add(new Vector3(F(f[1]), F(f[2]), F(f[3]))); break;
                case "ground": vertices[((int)F(f[1]), (int)F(f[2]))] = F(f[3]); break;
            }
        }
        return (plan, walked, (x, z) => BuriedPieces.MeshHeight(x, z, (i, k) => vertices.TryGetValue((i, k), out float h) ? h : 60f));
    }

    private static StairPiece FirstWalked(StairPlan plan) => plan.Pieces.First(p => p.Kind != StairPieceKind.Support);

    /// <summary>
    /// The Dvergr town entrance's descent (on a generated world, its entrance at 5888,-5440; Fixtures/location-foot-dvergr-entrance.txt): a 4 m
    /// black marble staircase down from its road, its foot a floor row on the entrance's landing at (5878.0, 34.56, -5463.0). The
    /// end reader reads that foot a gap (walk-off -0.37, "reverse": the landing falls off its far edge). A floor finisher of its own would lay
    /// a 2 m floor off the row's side facing the Location (judged by that side's 2 m length while the end reader reads a 4 m
    /// staircase straight on only), and the reader would still read a gap (-0.24): refused. Finished by the one foot owner, the table
    /// in its order (a floor, stairs down in place, ...), each judged by the end reader on the ground as its cuts leave it: the
    /// reverse's stair down in place, straight on, the end reader reading it finished.
    /// </summary>
    [Fact]
    public void ADescentsFootOnItsLocationIsFinishedByTheOneFootOwnerAsTheEndReaderReadsIt()
    {
        var (plan, walked, ground) = Load("location-foot-dvergr-entrance.txt");
        Assert.Null(plan.Foot);
        Vector3 foot = StairLayout.WalkedFoot(plan)!.Value;
        Assert.True(Vector3.Distance(foot, walked) < 0.01f, $"walked foot {foot}, laid {walked}");
        Assert.Equal(new[] { StairEnds.Case.Reverse, StairEnds.Case.Floor }, StairLayout.FootCases(plan, ground, RoadStairRuns.WidthOf(plan)));
        Assert.False(RoadStairRuns.FootFinished(plan, ground, TestRecord.Current), "as laid");
        int laid = plan.Pieces.Count;
        float heading = StairLayout.Footprint(FirstWalked(plan)).heading;

        Vector2? meet = RoadStairRuns.FinishLocationFoot(plan, ground, _ => true, out bool finished, TestRecord.Current);

        Assert.True(finished);
        Assert.True(RoadStairRuns.FootFinished(plan, ground, TestRecord.Current));
        Assert.NotNull(meet);
        // A stair down in place, a whole row (4 m), straight on: the walk's own heading, never a floor turned off the side.
        var added = plan.Pieces.Take(plan.Pieces.Count - laid).Where(p => p.Kind != StairPieceKind.Support).ToList();
        Assert.Equal(2, added.Count);
        Assert.All(added, p => Assert.Equal(StairPieceKind.Stair, p.Kind));
        Assert.All(added, p => Assert.Equal(0f, Mathf.DeltaAngle(StairLayout.Footprint(p).heading, heading), 2));
        Assert.Equal(foot.y - StairLayout.PieceRise, plan.Foot!.Value.y, 3);
        Assert.Equal(new Vector2(plan.Foot.Value.x, plan.Foot.Value.z), meet!.Value);
    }

    /// <summary>The same foot where the approach's own refusals take every finish (fits): none is kept, the plan stays as laid,
    /// and the end reader, the one acceptance, does not accept it, so the approach refuses it (RoadStairRuns.NoWayOffItsFoot) and
    /// tries its next aim; the layout's own height for the foot is never taken as finished.</summary>
    [Fact]
    public void ADescentsFootTheEndReaderReadsUnfinishedIsNotAcceptedByItsLayout()
    {
        var (plan, _, ground) = Load("location-foot-dvergr-entrance.txt");
        StairPlan before = plan.Copy(deepPieces: true);

        Vector2? meet = RoadStairRuns.FinishLocationFoot(plan, ground, _ => false, out bool finished, TestRecord.Current);

        Assert.Null(meet);
        Assert.False(finished);
        Assert.Null(plan.Foot);
        Assert.Equal(before.Pieces.Count, plan.Pieces.Count);
        Assert.True(before.Pieces.Zip(plan.Pieces, (a, b) => a.Position == b.Position && a.Prefab == b.Prefab).All(x => x));
    }

    /// <summary>
    /// The foot-floor hold (RoadNetworkGenerator.PlanEntryFrom) holds a refused entry foot's road to where the foot is walked
    /// (StairLayout.WalkedFoot): its first stair's low edge over a sunk step, at the road's own height. The end reader reads the
    /// sunk step (buried in the road on purpose) as the foot's last stair where the finished ground leaves it unburied, its low edge
    /// a rise under; held there, the road's end would stand
    /// a rise under the foot and the held re-judge read "foot over its road" (as at 4201.1,-5687.3: road 42.61,
    /// walked foot 42.6, sunk edge 41.6). The walked foot is the height a road meets.
    /// </summary>
    [Fact]
    public void TheEntryFootHoldHoldsTheRoadToTheWalkedFootNotItsSunkStep()
    {
        float Ramp(float x, float z) => z < 0f ? 0f : z < 8f ? z : 8f;
        StairPlan plan = StairLayout.Build(new Vector2(0f, -4f), new Vector2(0f, 12f), Ramp, sunkFoot: true);
        Assert.True(plan.Reached && plan.SunkPieces > 0 && plan.Foot.HasValue, plan.Reason);
        Vector3 walked = StairLayout.WalkedFoot(plan)!.Value;
        Assert.Equal(plan.Foot!.Value, walked);
        // The hold reads the walked foot (not the end reader's edge) for the road's height.
        string source = File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "RoadNetworkGenerator.cs"));
        Assert.Contains("[last] = walkedFoot.y", source);
        Assert.DoesNotContain("[last] = footWalk.y", source);
    }

    /// <summary>Every step the planners accept under the ground they read (RoadStairRuns.SurfaceUnderGroundAllowed, the
    /// one-sided band a raised landing's and an onward floor's corners are laid by) and every step they accept between two
    /// surfaces (StairLayout.Walkable at StairLayout.StepUp) the end reader accepts on the finished ground
    /// (StairLayout.Walkable inside StairLayout.OnTheFinishedGround, StairLayout.FinishedStepUp): a planner may propose, but
    /// never accepts a height the end reader then refuses for its arithmetic.</summary>
    [Fact]
    public void EveryStepThePlannersAcceptTheEndReaderAccepts()
    {
        foreach (float surface in new[] { 0f, 34.56f, 66.32f, 102.43f })
            for (int i = 0; i <= 2000; i++)
            {
                float d = i * 0.0005f;
                bool under = RoadStairRuns.SurfaceUnderGroundAllowed(surface, surface + d);
                bool planned = StairLayout.Walkable(surface, surface + d), plannedBelow = StairLayout.Walkable(surface, surface - d);
                bool read, readBelow;
                using (StairLayout.OnTheFinishedGround()) { read = StairLayout.Walkable(surface, surface + d); readBelow = StairLayout.Walkable(surface, surface - d); }
                Assert.False(under && !read, $"the ground {d:F4} m over a surface at {surface}: the planner's band accepts it, the end reader not");
                Assert.False(planned && !read, $"{d:F4} m up from {surface}: planned walkable, read not");
                Assert.False(plannedBelow && !readBelow, $"{d:F4} m down from {surface}: planned walkable, read not");
            }
    }
}
