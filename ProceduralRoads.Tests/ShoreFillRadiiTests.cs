using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class ShoreFillRadiiTests
{
    private sealed class Shore : WorldGenerator
    {
        public float WaterX, Depth;
        public override float GetHeight(float x, float z) =>
            x > WaterX ? RoadConstants.ShallowWaterHeight - Depth : 31f;
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2.5f)]
    public void TinyReachSamplesOnlyTheHalfAndFullRadiiAcrossCallers(float depth)
    {
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests,
            RoadRules.Ambient with { SqueezeCorridor = 12f, ShoreFillDepth = 2f, FillSpread = 1f });
        var world = new Shore { Depth = depth };
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 10f) });
        try
        {
            Vector2 p = new(21.999f, 0f);
            float reach = RoadPathfinder.SqueezeCorridor - RoadLocationProtection.EdgeDistance(p, RoadPathfinder.SqueezeCorridor);
            Assert.InRange(reach, 0f, 0.002f);
            world.WaterX = p.x + reach;
            // The old tolerance admitted many samples beyond this full radius.
            Assert.False(RoadShoreFill.Squeezed(world, p, buildable: false, out _, TestRecord.Current));
            Assert.False(RoadShoreFill.Squeezed(world, p, buildable: true, out _, TestRecord.Current));
            Assert.False(new RoadPathfinder(world, RoadRules.Plain).LocationShoreSqueeze(p));
            Assert.False(RoadShoreFill.LetThrough(world, p, out _, TestRecord.Current));
            float width = reach * 0.5f;
            Assert.Equal(0f, RoadShoreFill.Reach(world, p, width, TestRecord.Current));
            var points = new List<RoadSpatialGrid.RoadPoint> { new(p, width, 31f) };
            Assert.Equal(0f, RoadTerrainModifier.FillExtras(points, world, TestRecord.Current)![0]);

            // Both intended radii are still read, including water at the full radius only.
            foreach (float fraction in new[] { 0.25f, 0.75f })
            {
                world.WaterX = p.x + reach * fraction;
                Assert.True(RoadShoreFill.Squeezed(world, p, buildable: false, out _, TestRecord.Current));
                bool unbuildable = depth > RoadShoreFill.FillDepth;
                Assert.Equal(unbuildable, RoadShoreFill.Squeezed(world, p, buildable: true, out _, TestRecord.Current));
                Assert.Equal(unbuildable, new RoadPathfinder(world, RoadRules.Plain).LocationShoreSqueeze(p));
                Assert.Equal(!unbuildable, RoadShoreFill.LetThrough(world, p, out _, TestRecord.Current));
                float expected = unbuildable ? 0f : reach - width * 0.5f;
                Assert.Equal(expected, RoadShoreFill.Reach(world, p, width, TestRecord.Current));
                // One reader: the shore reads the ground the writer levels from (the rendered ground, water a vertex past
                // the point already ramps it down). The road stands on that ground here, so the fill spread's own share
                // (a fill over a metre) adds nothing and the shore's shoulder is the whole extra.
                Assert.Equal(NaturalGround.UnderTheWriter(p.x, p.y, world), RoadWater.Ground(world, p));
                var onGround = new List<RoadSpatialGrid.RoadPoint> { new(p, width, RoadWater.Ground(world, p)) };
                Assert.Equal(expected, RoadTerrainModifier.FillExtras(onGround, world, TestRecord.Current)![0]);
            }
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
    }
}
