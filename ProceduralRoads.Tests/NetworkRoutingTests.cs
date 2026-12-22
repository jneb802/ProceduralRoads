using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class NetworkRoutingTests
{
    private static RoadConnectionPlanner.Location P(string name,float x) => new(name,new Vector3(x,0,0),0);

    /// <summary>Pricing stopped on several workers at once ends as a stop, as on one; with a fault among them, as that fault.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PricingStoppedOnSeveralWorkersEndsAsAStop(bool faulted)
    {
        int workers = RoadParallel.Configured, islands = RoadParallel.IslandsRunning, asked = 0;
        using var both = new System.Threading.CountdownEvent(2);
        float? Price(RoadConnectionPlanner.Location a, RoadConnectionPlanner.Location b)
        {
            int turn = System.Threading.Interlocked.Increment(ref asked);
            if (turn <= 2) { both.Signal(); Assert.True(both.Wait(System.TimeSpan.FromSeconds(30))); }
            if (faulted && turn == 1) throw new InvalidOperationException("a fault");
            throw new OperationCanceledException();
        }
        try
        {
            RoadParallel.Configured = 4; RoadParallel.IslandsRunning = 1;
            Exception? ended = Record.Exception(() => RoadConnectionPlanner.Begin(Enumerable.Range(0, 9).Select(i => P("p" + i, i * 100f)).ToArray(),
                Price, _ => 1, (_, _) => { }, null, null, null, null, rooted: true));
            if (faulted) Assert.Contains(Assert.IsType<AggregateException>(ended).InnerExceptions, e => e is InvalidOperationException);
            else Assert.IsType<OperationCanceledException>(ended);
        }
        finally { RoadParallel.Configured = workers; RoadParallel.IslandsRunning = islands; }
    }

    [Fact]
    public void FailedProbeStillAttemptsAndReportsTheOrphan()
    {
        var attempted = new List<string>(); var reports = new List<string>();
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("boss",100) },
            (_,__)=>null,(_,__)=>false,
            p=>{attempted.Add(p.Name);return false;},_=>100,(p,r)=>reports.Add(p.Name+":"+r));
        Assert.Equal(new[] { "boss" },attempted);
        Assert.Contains(reports,r=>r.Contains("boss:new component"));
    }

    [Fact]
    public void UnpricedCandidateEdgeIsStillBuiltAtTheBuildBudget()
    {
        // A pricing probe runs at a reduced budget and the open-sea test is a
        // straight line. A location whose only candidate edge lost its price that
        // way must still be offered to the builder, which searches in full.
        var built = new List<string>(); var reports = new List<string>();
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("boss",100) },
            (_,__)=>null,
            (a,b)=>{built.Add(a.Name+"-"+b.Name);return true;},
            _=>false,_=>100,(p,r)=>reports.Add(p.Name+":"+r));
        Assert.Equal(new[] { "start-boss" },built);
        Assert.Contains(reports,r=>r.Contains("boss:joined"));
        Assert.DoesNotContain(reports,r=>r.Contains("new component"));
    }

    [Fact]
    public void UnpricedRetryPrefersTheNearestTreeLocationAndStopsWhenOneSucceeds()
    {
        var built = new List<string>();
        // "near" prices normally and joins the tree; "boss" has no price at all,
        // so its retry must try the nearer tree member first and then stop,
        // never falling back to the further "start".
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("near",100),P("boss",120) },
            (a,b)=> a.Name=="start" && b.Name=="near" ? 1 : (float?)null,
            (a,b)=>{built.Add(a.Name+"-"+b.Name);return true;},
            _=>false,_=>1,(_,__)=>{});
        Assert.Equal(new[] { "start-near","near-boss" },built);
    }

    [Fact]
    public void UnpricedRetryDoesNotRunWhenTheReverseSearchAlreadyJoined()
    {
        int builds=0;
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("boss",100) },
            (_,__)=>null,(_,__)=>{builds++;return true;},_=>true,_=>1,(_,__)=>{});
        Assert.Equal(0,builds);
    }

    [Fact]
    public void FailedBuildCanUseAnotherPricedEdge()
    {
        var attempts = new List<string>();
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("a",100),P("b",200) },
            (a,b)=> a.Name=="start" && b.Name=="a" ? 1 : a.Name=="start" ? 2 : 3,
            (a,b)=>{ attempts.Add(a.Name+"-"+b.Name);return !(a.Name=="start" && b.Name=="b"); },
            _=>false,_=>1,(_,__)=>{});
        Assert.Equal(new[] { "start-a","start-b","a-b" },attempts);
    }

    [Fact]
    public void FailedPricedBuildIsNotReclassifiedAsAnUntriedProbe()
    {
        int builds=0;
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("boss",100) },
            (_,__)=>1,(_,__)=>{builds++;return false;},_=>false,_=>1,(_,__)=>{});
        Assert.Equal(1,builds);
    }

    [Fact]
    public void FailedUnpricedPairIsNotRetriedFromItsOtherEndpoint()
    {
        int builds=0;
        // Start is beyond the candidate radius. Boss and neighbour have only
        // each other to try, and priority visits the boss first.
        RoadConnectionPlanner.Connect(new[] { P("start",4000),P("boss",0),P("neighbour",100) },
            (_,__)=>null,(_,__)=>{builds++;return false;},_=>false,
            name=>name=="boss" ? 100 : 1,(_,__)=>{});
        Assert.Equal(1,builds);
    }

    [Fact]
    public void BuildingToAPendingNeighbourHandlesBothEndpointsOnce()
    {
        var builds=new List<string>(); var reports=new List<string>();
        RoadConnectionPlanner.Connect(new[] { P("start",4000),P("boss",0),P("neighbour",100) },
            (_,__)=>null,(a,b)=>{builds.Add(a.Name+"-"+b.Name);return true;},_=>false,
            name=>name=="boss" ? 100 : 1,(p,r)=>reports.Add(p.Name+":"+r));
        Assert.Equal(new[] { "neighbour-boss" },builds);
        Assert.Equal(2,reports.Count);
        Assert.Single(reports.Where(r=>r.StartsWith("boss:")));
        Assert.Single(reports.Where(r=>r.StartsWith("neighbour:")));
        Assert.DoesNotContain(reports,r=>r.Contains("new component"));
    }

    private sealed class FlatGround : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        { weight = 0; width = 0; }
    }

    /// <summary>FindPathToNetwork returns null both when it fails and when the
    /// start is served already, by the caller's own test of the exact point (a plain point's,
    /// RoadNetworkGenerator.Reached, as RoadNetworkGenerator.JoinTo asks it), so a destination
    /// the network already serves is not read as unreachable and given a road of its own.</summary>
    [Fact]
    public void AlreadyOnTheNetworkIsNotReportedAsAFailedSearch()
    {
        using var scope = new ValheimWorldScope();
        RoadSpatialGrid.Clear();
        try
        {
            var world = new FlatGround();
            scope.WithWorld(world);
            var finder = new RoadPathfinder(world, RoadRules.Plain);
            RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, 4, world, RoadRules.Plain);
            RoadSpatialGrid.FinalizeRoadNetwork();

            var path = finder.FindPathToNetwork(new Vector2(0, 0), RoadPathfinder.CellSize, () => RoadNetworkGenerator.Reached(new Vector2(0, 0), null, TestRecord.Current));
            Assert.Null(path);
            Assert.True(finder.AlreadyOnNetwork, "a start already served is not a failure");

            var away = finder.FindPathToNetwork(new Vector2(4000, 4000), RoadPathfinder.CellSize, () => RoadNetworkGenerator.Reached(new Vector2(4000, 4000), null, TestRecord.Current));
            Assert.False(finder.AlreadyOnNetwork, "a real search must not claim it was already connected");
            Assert.Null(away);
        }
        finally { RoadSpatialGrid.Clear(); }
    }

    [Fact]
    public void SuccessfulBranchDoesNotAlsoBuildThePricedPair()
    {
        int pairs=0;
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("a",100) },
            (_,__)=>1,(_,__)=>{pairs++;return true;},_=>true,_=>1,(_,__)=>{});
        Assert.Equal(0,pairs);
    }

    [Fact]
    public void LongUnpricedPairIsStillReported()
    {
        int probes=0; int reports=0;
        RoadConnectionPlanner.Connect(new[] { P("start",0),P("far",5000) },
            (_,__)=>{probes++;return 1;},(_,__)=>false,_=>false,_=>1,(_,__)=>reports++);
        Assert.Equal(0,probes);
        Assert.Equal(1,reports);
    }

    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x,float z)=>40;
        public override void GetRiverWeight(float x,float z,out float weight,out float width)
        {weight=0;width=0;}
    }

    [Fact]
    public void ReverseSearchEndsOnAnActualRoadPoint()
    {
        RoadSpatialGrid.Clear();
        try
        {
            var world=new Flat();
            RoadSpatialGrid.AddRoadPath(new() {new Vector2(-80,0),new Vector2(80,0)},4,world, RoadRules.Plain);
            var path=new RoadPathfinder(world, RoadRules.Plain).FindPathToNetwork(new Vector2(0,100), RoadPathfinder.CellSize,()=>false, // no road within reach of the start
                new[] {new Vector2(-80,0),new Vector2(80,0)});
            Assert.NotNull(path);
            var end=path![path.Count-1];
            Assert.True(RoadSpatialGrid.TryGetRoadWithin(end,0.01f,out _));
            Assert.InRange(Math.Abs(end.y),0,0.01f);
        }
        finally {RoadSpatialGrid.Clear();}
    }

    [Fact]
    public void Vector3BuilderProvidesSamplesToTheNextReverseBranch()
    {
        using var scope=new ValheimWorldScope();
        RoadNetworkGenerator.Reset();
        try
        {
            scope.WithWorld(new Flat());
            typeof(RoadNetworkGenerator).GetField("m_pathfinder",
                System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!
                .SetValue(null,new RoadPathfinder(WorldGenerator.instance, RoadRules.Plain));
            var hints=new List<Vector2>();
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(0,40,0),0,
                new Vector3(80,40,0),0,4,"fixture",hints, TestRecord.Current));
            Assert.NotEmpty(hints);
            Assert.All(hints,p=>Assert.InRange(System.Math.Abs(p.y),0,0.01f));
        }
        finally { RoadNetworkGenerator.Reset(); }
    }

    [Fact]
    public void ProbeBudgetDoesNotMutateBuildBudget()
    {
        var finder=new RoadPathfinder(new Flat(), RoadRules.Plain);
        int original=finder.MaxIterations;
        Assert.Null(finder.FindPath(new Vector2(0,0),new Vector2(800,0),iterationLimit:1));
        Assert.Equal(original,finder.MaxIterations);
        Assert.NotNull(finder.FindPath(new Vector2(0,0),new Vector2(80,0)));
        Assert.True(finder.LastPathCost>0);
    }

    [Fact]
    public void AFailedJoinIsNotRunAgainUntilTheIslandNetworkChanges()
    {
        int runs = 0;
        var joins = new RoadNetworkGenerator.FailedJoins(_ => { runs++; return false; });
        var location = P("cave", 100);
        Assert.False(joins.Join(location));
        Assert.False(joins.Join(location));
        Assert.Equal(1, runs);
        // Another location is asked on its own.
        Assert.False(joins.Join(P("tower", 200)));
        Assert.Equal(2, runs);
        // A write to the island's network forgets every failed join.
        RoadNetworkGenerator.IslandNetworkChanged();
        Assert.False(joins.Join(location));
        Assert.Equal(3, runs);
        Assert.False(joins.Join(location));
        Assert.Equal(3, runs);
    }

    [Fact]
    public void AJoinThatWonOrWroteBeforeFailingIsAskedAgain()
    {
        int runs = 0;
        var won = new RoadNetworkGenerator.FailedJoins(_ => { runs++; return true; });
        Assert.True(won.Join(P("cave", 100)));
        Assert.True(won.Join(P("cave", 100)));
        Assert.Equal(2, runs);
        runs = 0;
        var wrote = new RoadNetworkGenerator.FailedJoins(_ => { runs++; RoadNetworkGenerator.IslandNetworkChanged(); return false; });
        Assert.False(wrote.Join(P("cave", 100)));
        Assert.False(wrote.Join(P("cave", 100)));
        Assert.Equal(2, runs);
    }

    [Fact]
    public void ANetworkWriteMovesTheIslandNetworkVersion()
    {
        int before = RoadNetworkGenerator.IslandNetworkVersion;
        var centre = new Vector2(91234f, -91234f);
        PlacedLocations.MarkLanded(centre);
        Assert.NotEqual(before, RoadNetworkGenerator.IslandNetworkVersion);
        before = RoadNetworkGenerator.IslandNetworkVersion;
        StairStructures.MarkLaid(new[] { centre });
        Assert.NotEqual(before, RoadNetworkGenerator.IslandNetworkVersion);
    }
}
