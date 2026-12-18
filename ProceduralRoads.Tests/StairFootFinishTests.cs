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
/// A staircase's own foot with no road past it (RoadStairRuns.Lay: finished onto nothing) is finished by the end rule onto the
/// ground past it, in the order a top is (StairLayout.FinishFoot: landing first, then a stair down, bare last), and the end
/// audit reads it finished, never left bare where its rule chooses a stair down.
/// </summary>
[Collection("StairLayout")]
public class StairFootFinishTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public StairFootFinishTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset(); }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    /// <summary>The ground a fixture was laid out on, its whole-metre vertices and the game's mesh between them; off them, high
    /// dry ground.</summary>
    private sealed class CapturedWorld : WorldGenerator
    {
        public readonly Dictionary<(int, int), float> Vertices = new();
        public float Vertex(int i, int k) => Vertices.TryGetValue((i, k), out float h) ? h : 60f;
        public override float GetHeight(float wx, float wy) => BuriedPieces.MeshHeight(wx, wy, Vertex);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Fixtures/stair-foot-no-road-bank.txt: the plan as laid before its foot was finished, and its world.</summary>
    private static (StairPlan plan, CapturedWorld world) Load()
    {
        var plan = new StairPlan { Reached = true };
        var world = new CapturedWorld();
        foreach (string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "stair-foot-no-road-bank.txt")))
        {
            if (line.StartsWith("#", StringComparison.Ordinal) || line.Trim() == "") continue;
            string[] f = line.Split(',');
            switch (f[0])
            {
                case "plan":
                    plan.Foot = new Vector3(F(f[1]), F(f[2]), F(f[3]));
                    plan.StartHeading = F(f[4]);
                    plan.SunkPieces = int.Parse(f[5], CultureInfo.InvariantCulture);
                    plan.Kit = f[7];
                    plan.Reversed = f[8] == "True";
                    plan.End = new Vector3(F(f[9]), F(f[10]), F(f[11]));
                    plan.EndHeading = F(f[12]);
                    break;
                case "plpiece":
                    plan.Pieces.Add(new StairPiece
                    {
                        Kind = (StairPieceKind)Enum.Parse(typeof(StairPieceKind), f[1]), Prefab = f[2],
                        Position = new Vector3(F(f[3]), F(f[4]), F(f[5])), YawDegrees = F(f[6]), Sunk = f[7] == "True",
                    });
                    break;
                case "cut": plan.Cuts.Add(new Vector3(F(f[1]), F(f[2]), F(f[3]))); break;
                case "ground": world.Vertices[((int)F(f[1]), (int)F(f[2]))] = F(f[3]); break;
            }
        }
        return (plan, world);
    }

    /// <summary>The ground as the plan's own cuts leave it, as the end audit's mesh reads it.</summary>
    private static Func<float, float, float> Finished(StairPlan plan, CapturedWorld world) => (x, z) =>
        BuriedPieces.MeshHeight(x, z, (i, k) => RoadTerrainModifier.GroundAfterCuts(world.Vertex(i, k), plan.Cuts, i, k));

    /// <summary>
    /// A road staircase set off at its road's first point on a side slope (offline, Fixtures/stair-foot-no-road-bank.txt): its
    /// foot's corners on either side of a bank, read at 4 m as the step back's case and the short's (the corners disagree).
    /// Laid bare, the audit reads it a gap. Its case's own rows (the step back's, more floors
    /// on out from it) end short of the bank: past them it climbs 1.35 m within the room beyond (one
    /// road width beyond the exit, the floors laid past counting, at no more than the road's grade over it), so no finish has a way
    /// off and the foot is left unfinished (its road refused, <see cref="AFootNoFinishFitsRefusesItsRoad"/>). The step back's floors are not
    /// laid as its finish here; a foot finished by its case's rows onto room beyond
    /// is pinned by BackToBackFinishTests.AFootWhereBothFinishesFitIsFinishedBackToBack.
    /// </summary>
    [Fact]
    public void AFootWithNoRoadPastItOnABankHasNoFinishWithRoomBeyond()
    {
        var (plan, world) = Load();
        _scope.WithWorld(world);
        Func<float, float, float> ground = (x, z) => RoadStairRuns.GroundAt(x, z, world);
        Assert.Equal(StairEnds.Case.StepBack, StairLayout.FootCases(plan, ground, RoadStairRuns.Width)[0]);
        StairEnds.End bare = RoadStairRuns.FootEnd(plan, Finished(plan, world), TestRecord.Current)!;
        Assert.True(bare.Verdict == StairEnds.Verdict.Gap, "laid bare: " + StairEnds.Line(bare));

        var path = new List<Vector2> { new(plan.Foot!.Value.x, plan.Foot.Value.z), new(plan.End.x, plan.End.z) };
        Assert.Null(RoadStairRuns.FinishFootOntoNothing(plan, path, 0, 1, world, new List<RoadStairSpan>(), null, TestRecord.Current, null));
        Assert.False(RoadStairRuns.FootFinished(plan, ground, TestRecord.Current));
    }
    /// <summary>The run a plan's road would store (as the end reader reads a foot, RoadStairRuns.FootEnd).</summary>
    private static StairRun RunOf(StairPlan plan)
    {
        StairPiece foot = plan.Pieces.Find(p => p.Kind != StairPieceKind.Support)!;
        StairLayout.TerminalExit? exit = StairLayout.Terminal(plan);
        Vector2 top = exit != null ? new Vector2(exit.Edge.x, exit.Edge.z) : new Vector2(plan.End.x, plan.End.z);
        return StairRun.FromPlan(new Vector2(foot.Position.x, foot.Position.z), top, RoadStairRuns.Width, plan);
    }

    /// <summary>
    /// A foot no finish fits refuses its road (refuse and reroute, as a top it cannot finish; not left
    /// for the end audit). The captured foot with no road past it, laid bare, has no way off by the one floor-lands rule (a
    /// floor laid off it would not land; read at either corner, it was a way off but unfinished): the one finished-connection
    /// verdict every path asks of a road (RoadStairRuns.ConnectionRefusal, from generation's commit and from a planned road's
    /// check, BuiltRoadRefusal, for marked manual roads and approach trials) refuses it, on the finished ground the end audit
    /// reads. No finish of it has room beyond (<see cref="AFootWithNoRoadPastItOnABankHasNoFinishWithRoomBeyond"/>):
    /// still refused after the finisher tried.
    /// </summary>
    [Fact]
    public void AFootNoFinishFitsRefusesItsRoad()
    {
        var (plan, world) = Load();
        _scope.WithWorld(world);
        var span = new RoadStairSpan { Plan = plan, NoRoadAtFoot = true };
        var roads = new List<RoadSpatialGrid.PlannedPath>();
        Assert.Equal(RoadStairRuns.NoWayOffItsEnd, RoadStairRuns.ConnectionRefusal(new[] { span }, roads, out Vector2 at,
            TestRecord.Current, new List<StairRun> { RunOf(plan) }, _ => Finished(plan, world)));
        Assert.True(Vector2.Distance(at, new Vector2(plan.Foot!.Value.x, plan.Foot.Value.z)) < 3f, $"refused at {at}");

        var path = new List<Vector2> { new(plan.Foot!.Value.x, plan.Foot.Value.z), new(plan.End.x, plan.End.z) };
        Assert.Null(RoadStairRuns.FinishFootOntoNothing(plan, path, 0, 1, world, new List<RoadStairSpan>(), null, TestRecord.Current, null));
        Assert.Equal(RoadStairRuns.NoWayOffItsEnd, RoadStairRuns.ConnectionRefusal(new[] { span }, roads, out _, TestRecord.Current, new List<StairRun> { RunOf(plan) }, _ => Finished(plan, world)));
    }
}
