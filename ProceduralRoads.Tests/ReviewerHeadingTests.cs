using System.Collections.Generic;
using UnityEngine;
using Xunit;
namespace ProceduralRoads.Tests;
public class ReviewerHeadingTests
{
    /// <summary>Two 12 m square banks 32 m apart across a river: the least a bank where the search can meet a river bridge's ends
    /// at their gates (StructureEnds.Gates; a smaller patch has no room for an end, and the jump is never bought).</summary>
    private class SmallBanks : WorldGenerator
    {
        bool Land(float x,float z) => Mathf.Abs(z)<6f && (Mathf.Abs(x)<6f || Mathf.Abs(x-32f)<6f);
        public override float GetHeight(float x,float z) => Land(x,z) ? 33f : 26f;
        public override Heightmap.Biome GetBiome(float x,float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x,float z,out float weight,out float width) {weight=Land(x,z)?0f:1f;width=32f;}
    }
    [Fact]
    public void AcceptedRiverJumpMustNotLoseItsBridgeInPostprocessing()
    {
        var world=new SmallBanks();
        var router=new RoadPathfinder(world, RoadRules.Plain){Bridges=true,Fords=false};
        var path=router.FindPath(new Vector2(0,0),new Vector2(32,0));
        Assert.NotNull(path);
        Assert.True(path!.Count>=2);
        var crossings=RoadCrossingDetector.Detect(path,world, RoadRules.Plain,bridges:true,fords:false);
        Assert.True(crossings.Count>0,$"router accepted {path.Count} waypoints spanning 32 m of river, but detector emitted {crossings.Count} crossings");
    }
}
