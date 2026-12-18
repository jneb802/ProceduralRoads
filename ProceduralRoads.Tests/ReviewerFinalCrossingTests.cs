using UnityEngine;
using Xunit;
namespace ProceduralRoads.Tests;
public class ReviewerFinalCrossingTests
{
    /// <summary>A causeway: a bank at 33 m (x -20..-12), a 12 m bank at 33 m round the goal (x 10..22: the least where the search
    /// can meet a river bridge's far end at its gates, StructureEnds.Gates), a cliff at 50 m further on (x 40..60), water
    /// between. The cliff is the wrong far bank a re-found crossing could take.</summary>
    private sealed class ShoreThenCliff : WorldGenerator
    {
        public override float GetHeight(float x,float z) => Mathf.Abs(z)>4 ? 26 : x >= -20 && x <= -12 ? 33 : Mathf.Abs(x-16)<6f ? 33 : x >= 40 && x <=60 ? 50 : 26;
        public override Heightmap.Biome GetBiome(float x,float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x,float z,out float weight,out float width) {weight=GetHeight(x,z)<30?1:0;width=52;}
    }
    [Fact]
    public void FinalCrossingMustRespectTheBankDeltaTheRouterAccepted()
    {
        var w=new ShoreThenCliff();
        var path=new RoadPathfinder(w, RoadRules.Plain){Bridges=true,Fords=false}.FindPath(new Vector2(-16,0),new Vector2(16,0));
        Assert.NotNull(path);
        var c=Assert.Single(RoadCrossingDetector.Detect(path!,w, RoadRules.Plain,bridges:true,fords:false));
        float delta=Mathf.Abs(w.GetHeight(c.ToBank.x,c.ToBank.y)-w.GetHeight(c.FromBank.x,c.FromBank.y));
        Assert.True(delta<=RoadConstants.MaxBridgeBankDelta,
            $"priced jump: (-16,0)->(16,0), heights 33/33; built banks ({c.FromBank.x},{c.FromBank.y})->({c.ToBank.x},{c.ToBank.y}), delta {delta}, cap {RoadConstants.MaxBridgeBankDelta}");
    }
}
