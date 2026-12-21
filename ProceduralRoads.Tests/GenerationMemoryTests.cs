using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// The memory a generation keeps for speed (GenerationMemory) never changes its roads: a staircase laid again from the
/// nodes the pool took back is the one laid first, and a search piece taken back from the pool is a new one in every field.
/// </summary>
public class GenerationMemoryTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    private sealed class SharedFloorValleyWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => CantileverTests.SharedFloorValleyGround(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 76;
    }

    /// <summary>The road through a valley (StairRowLayTests.ValleyRoad): down to the bottom at index 4, up to index 6.</summary>
    private static readonly List<Vector2> ValleyRoad = new()
    {
        new(4360f, 6448f), new(4368f, 6448f), new(4376f, 6448f), new(4386f, 6448f),
        new(4392f, 6440f),
        new(4400f, 6440f), new(4408f, 6448f), new(4416f, 6448f), new(4424f, 6448f),
    };

    public GenerationMemoryTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static List<RoadStairSpan>? LayValley(WorldGenerator world)
    {
        var steps = new List<(Vector2 from, Vector2 to)> { (ValleyRoad[3], ValleyRoad[4]), (ValleyRoad[4], ValleyRoad[5]), (ValleyRoad[5], ValleyRoad[6]) };
        RoadStairRuns.ResetCache();
        return RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
    }

    private static Type NodeType => typeof(StairLayout).GetNestedType("Node", BindingFlags.NonPublic)!;
    private static int PooledHere =>
        (int)typeof(StairLayout).GetNestedType("NodePool", BindingFlags.NonPublic)!.GetProperty("Kept", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    [Fact]
    public void AStaircaseLaidFromThePoolIsTheOneLaidFirst()
    {
        var world = new SharedFloorValleyWorld();
        _scope.WithWorld(world);
        List<RoadStairSpan>? first = LayValley(world);
        Assert.NotNull(first);
        Assert.True(PooledHere > 0, "the search took nothing from the pool");
        // Laid again, from the nodes the first layout gave back.
        List<RoadStairSpan>? reused = LayValley(world);
        var differences = StairRowLayTests.Differences(first, reused);
        Assert.True(differences.Count == 0, "from the pool: " + string.Join("; ", differences));
    }

    /// <summary>
    /// The generation's caches only remember: an accepted road's staircase, as that road edited it, is the layout its key gives
    /// for the rest of the generation (RoadStairRuns.Laid, the laid network's decision), and every cache forgetting what it
    /// holds (GenerationCaches.ForgetAll, as any eviction would) hands the next road the same staircase (the plan cache never
    /// holds that decision, so no eviction changes the network).
    /// </summary>
    [Fact]
    public void ForgettingEveryCacheKeepsAnAcceptedRoadsStaircaseAsItEditedIt()
    {
        var world = new SharedFloorValleyWorld();
        _scope.WithWorld(world);
        var steps = new List<(Vector2 from, Vector2 to)> { (ValleyRoad[3], ValleyRoad[4]), (ValleyRoad[4], ValleyRoad[5]), (ValleyRoad[5], ValleyRoad[6]) };
        List<RoadStairSpan>? first = LayValley(world);
        Assert.NotNull(first);
        RoadStairSpan edited = first!.First(s => !s.Existing && s.Plan.Pieces.Count > 0);
        // The road's edit (as a span cutting a flight back, a foot dropped into a shared floor): a piece raised, within the lift under a walker's headroom
        // (RoadRockPolicy.ClearanceLift), so the edited staircase stays clear of its own walk (StairLayout.OverItsOwnWalk:
        // raised a half rise, the piece would stand in its neighbour's headroom and the layout be refused when laid again).
        int mid = edited.Plan.Pieces.Count / 2;
        StairPiece piece = edited.Plan.Pieces[mid];
        piece.Position += new Vector3(0f, RoadRockPolicy.ClearanceLift / 2f, 0f);
        edited.Plan.Pieces[mid] = piece;
        Vector3 at = piece.Position;
        RoadStairRuns.Laid(StairRun.FromPlan(ValleyRoad[edited.FromIndex], ValleyRoad[edited.ToIndex], RoadStairRuns.Width, edited.Plan), edited.Plan, edited.Kit);

        List<RoadStairSpan>? again = RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(again);
        Assert.Contains(again!, s => s.Plan.Pieces.Any(p => p.Position == at));
        GenerationCaches.ForgetAll();
        List<RoadStairSpan>? forgotten = RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        var differences = StairRowLayTests.Differences(again, forgotten);
        Assert.True(differences.Count == 0, "every cache forgotten: " + string.Join("; ", differences));
    }

    /// <summary>
    /// A run that leaves the network (RoadStairRuns.ForgetLaid, as a drained island's runs go before it is built again from its
    /// start in the same session) takes the layout its accepted road committed with it: the next road asking the same key is laid
    /// out afresh, as the first road was, not handed the plan as the gone road edited it (only the laid
    /// record went, and the island's next attempt met the drained attempt's edits).
    /// </summary>
    [Fact]
    public void AForgottenRunsStaircaseIsLaidOutAfreshNotAsItsRoadEditedIt()
    {
        var world = new SharedFloorValleyWorld();
        _scope.WithWorld(world);
        var steps = new List<(Vector2 from, Vector2 to)> { (ValleyRoad[3], ValleyRoad[4]), (ValleyRoad[4], ValleyRoad[5]), (ValleyRoad[5], ValleyRoad[6]) };
        List<RoadStairSpan>? first = LayValley(world);
        Assert.NotNull(first);
        // Before any road is accepted: the layout the key gives fresh.
        List<RoadStairSpan>? fresh = RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        RoadStairSpan edited = first!.First(s => !s.Existing && s.Plan.Pieces.Count > 0);
        int mid = edited.Plan.Pieces.Count / 2;
        // The road's edit on its own piece (a plan's copy shares its pieces with the layout kept, StairPlan.Copy).
        StairPiece piece = edited.Plan.Pieces[mid].Copy();
        piece.Position += new Vector3(0f, RoadRockPolicy.ClearanceLift / 2f, 0f);
        edited.Plan.Pieces[mid] = piece;
        Vector3 at = piece.Position;
        Assert.DoesNotContain(fresh!, s => s.Plan.Pieces.Any(p => p.Position == at));
        var run =StairRun.FromPlan(ValleyRoad[edited.FromIndex], ValleyRoad[edited.ToIndex], RoadStairRuns.Width, edited.Plan);
        RoadStairRuns.Laid(run, edited.Plan, edited.Kit);
        List<RoadStairSpan>? again = RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.Contains(again!, s => s.Plan.Pieces.Any(p => p.Position == at));

        RoadStairRuns.ForgetLaid(new[] { run });
        Assert.Null(RoadStairRuns.LaidPlan(run));
        List<RoadStairSpan>? afresh = RoadStairRuns.Lay(ValleyRoad, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(afresh);
        Assert.DoesNotContain(afresh!, s => s.Plan.Pieces.Any(p => p.Position == at));
        var differences = StairRowLayTests.Differences(fresh, afresh);
        Assert.True(differences.Count == 0, "after the run was forgotten: " + string.Join("; ", differences));
    }

    [Fact]
    public void ANodeTakenBackFromThePoolIsNewInEveryField()
    {
        object fresh = Activator.CreateInstance(NodeType, nonPublic: true)!;
        object used = Activator.CreateInstance(NodeType, nonPublic: true)!;
        FieldInfo[] fields = NodeType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(fields.Length > 10);
        foreach (FieldInfo f in fields)
        {
            Type t = f.FieldType;
            object value = t == NodeType ? Activator.CreateInstance(NodeType, nonPublic: true)!
                : t == typeof(bool) ? true
                : t == typeof(int) ? 7
                : t == typeof(long) ? 7L
                : t == typeof(byte) ? (byte)7
                : t == typeof(sbyte) ? (sbyte)7
                : t == typeof(float) ? 7.5f
                : t == typeof(Vector2) ? new Vector2(3f, 4f)
                : t.IsEnum ? Enum.GetValues(t).GetValue(Enum.GetValues(t).Length - 1)!
                : t.IsArray ? Array.CreateInstance(t.GetElementType()!, 1)
                : throw new InvalidOperationException($"a field of a type this test does not set: {f.Name} {t}");
            f.SetValue(used, value);
            Assert.NotEqual(f.GetValue(fresh), f.GetValue(used));
        }
        NodeType.GetMethod("Reset")!.Invoke(used, null);
        foreach (FieldInfo f in fields)
            Assert.True(Equals(f.GetValue(fresh), f.GetValue(used)), $"{f.Name} is not reset");
    }
}
