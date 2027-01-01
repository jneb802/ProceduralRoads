using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The game's grass grows up through a staircase's treads and floors unless the ground under them is painted: its clutter
/// is kept only off a cleared texel (Heightmap.IsCleared: red, green or blue over half). The road paint
/// (RoadTerrainModifier.ApplyRoadPaint) paints the ground under every laid walking piece of a structure
/// (StructurePlans.LaidWalksNear: a staircase's steps, floors and fillers, a bridge's deck and end steps) as it paints a
/// road's core: each texel whose grass cell's middle lies inside a piece's footprint, where the ground stands no more than
/// RoadTerrainModifier.PaintBelow under the piece's underside; nothing outside the footprints, nothing under a piece held up
/// off the ground. A staircase's cut alone paints nothing, as before.
/// </summary>
public sealed class StairGrassPaintTests : IDisposable
{
    private const int Width = 64;
    private readonly ValheimWorldScope _scope = new();

    public StairGrassPaintTests()
    {
        RoadNetworkGenerator.Reset();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        StructureGround.Rebuild();
        _scope.Dispose();
    }

    /// <summary>A slope a flight climbs, with a 3 m dip it crosses on supports.</summary>
    private static float Ground(float x, float z) => 0.5f * z - (z > 10f && z < 16f ? 3f : 0f);

    private sealed class FlightWorld : SyntheticWorld
    {
        public override float GetHeight(float x, float z) => Ground(x, z);
    }

    private static int Index(int x, int z) => (z + Width / 2) * (Width + 1) + (x + Width / 2);

    private static bool Inside(StairSupport.Walk walk, Vector2 p)
    {
        Vector2 off = p - walk.Back;
        float on = Vector2.Dot(off, walk.Dir), side = Vector2.Dot(off, walk.Right);
        return on >= 0f && on <= walk.Depth && Mathf.Abs(side) <= walk.Across / 2f;
    }

    /// <summary>
    /// A stone flight up a slope and over a dip, in zone (0, 0), stored and written with only its cuts as road points: every
    /// texel whose grass cell's middle stands inside a laid walking piece's footprint, over ground within PaintBelow of the
    /// piece's underside, takes the clear-vegetation paint (cleared for the grass, NaturalPaintTests); every other texel is
    /// left as it was. Some texels under the
    /// pieces over the dip stay unpainted: those pieces stand on supports, well over the ground.
    /// </summary>
    [Fact]
    public void TheGroundUnderEveryLaidWalkingPieceIsPaintedAndNothingElse()
    {
        using var plain = PlainEarthworks.Apply();
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan);
        StairStructures.Add(run);

        var zone = new Vector2s(0, 0);
        List<StairSupport.Walk> walks = StructurePlans.LaidWalksNear(zone);
        // One walk per laid walking piece (StairStructures.AddWalks), none for a support.
        List<StructurePiece> laid = StairStructures.PiecesOf(run, WorldGenerator.instance!);
        int walking = laid.Count(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller);
        Assert.True(walking > 0);
        Assert.Equal(walking, walks.Count);

        var (painted, held) = WriteAndCheck(zone, plan.Cuts, walks);
        Assert.True(painted > 40, $"only {painted} texels painted under the flight");
        Assert.True(held > 0, "no piece over the dip stands off the ground");
    }

    /// <summary>Writes <paramref name="zone"/> with only <paramref name="cuts"/> as road points (a cut paints nothing) and
    /// checks every texel clear of its border: cleared (natural paint) where its grass cell's middle stands inside one of
    /// <paramref name="walks"/> over ground within PaintBelow of its underside, untouched everywhere else. Returns the texels
    /// painted and those under a piece left unpainted, held off the ground.</summary>
    private (int painted, int held) WriteAndCheck(Vector2s zone, IEnumerable<Vector3> cuts, List<StairSupport.Walk> walks)
    {
        Heightmap hm = _scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        Vector3 origin = ZoneSystem.GetZonePos(zone);
        var points = cuts.Select(c => RoadSpatialGrid.CutPoint(c, StairLayout.CutWidth)).ToList();
        // A cut deep under the ground, lowering nothing, should the flight need no cut here: the zone is written all the same.
        points.Add(RoadSpatialGrid.CutPoint(origin + new Vector3(-20f, -100f, -20f), StairLayout.CutWidth));
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);

        int painted = 0, held = 0;
        for (int z = -Width / 2 + 1; z < Width / 2; z++)
            for (int x = -Width / 2 + 1; x < Width / 2; x++)
            {
                float wx = origin.x + x, wz = origin.z + z;
                int i = Index(x, z);
                var middle = new Vector2(wx + 0.5f, wz + 0.5f);
                List<StairSupport.Walk> over = walks.Where(w => Inside(w, middle)).ToList();
                float ground = BiomeBlendedHeight.GetBlendedHeight(wx, wz, WorldGenerator.instance)
                    + (tc.m_modifiedHeight[i] ? tc.m_levelDelta[i] + tc.m_smoothDelta[i] : 0f);
                // Too close to the height limit to call either way from here: the writer reads its own ground.
                if (over.Any(w => Mathf.Abs(ground - (w.Underside - RoadTerrainModifier.PaintBelow)) < 0.05f)) continue;
                bool want = over.Any(w => ground >= w.Underside - RoadTerrainModifier.PaintBelow);
                // Natural paint: the game's own clear-vegetation paint, never the road's paved paint.
                bool cleared = tc.m_modifiedPaint[i] && tc.m_paintMask[i] == Heightmap.m_paintMaskClearVegetation;
                if (want)
                {
                    Assert.True(cleared, $"({wx}, {wz}) under a piece painted {(tc.m_modifiedPaint[i] ? tc.m_paintMask[i].ToString() : "nothing")}");
                    painted++;
                }
                else
                {
                    Assert.False(tc.m_modifiedPaint[i], $"({wx}, {wz}) painted {tc.m_paintMask[i]}, {(over.Count > 0 ? "under a piece held off the ground" : "outside every piece")}");
                    if (over.Count > 0) held++;
                }
            }
        return (painted, held);
    }

    /// <summary>A Mistlands face falling half a metre a metre toward -z from a rim at z = 0 (59.5 m), to a flat at 28 m from
    /// z = -63 (the deck flights' own test ground, DeckFlightTests).</summary>
    private sealed class FaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => wy >= 0f ? 59.5f : Mathf.Max(28f, 59.5f + 0.5f * wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 91;
    }

    /// <summary>
    /// A flight off a viaduct's deck (StructureEnds.Flight, joined to the network as a staircase with its deck top,
    /// StairRun.DeckTop) down a Mistlands face to the road: its steps and floors are walks like any staircase's
    /// (StairStructures.AddWalks), one per laid walking piece, and the ground under every one that stands on the face is
    /// painted, in each zone the flight crosses.
    /// </summary>
    [Fact]
    public void ADeckFlightsStepsArePaintedUnderAsAnyStaircases()
    {
        using var plain = PlainEarthworks.Apply();
        var world = new FaceWorld();
        _scope.WithWorld(world);
        var deck = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(0f, 1f), 60f, 0);
        var row = new StairContinuation(deck.Edge, 180f, deck.Height, StairPieceKind.Landing, 1);
        StairPlan plan = RoadStairRuns.DeckFlight(row, new Vector2(0f, -64f), false, StairKit.BlackMarble, world, RoadRules.Default);
        Assert.True(plan.Reached, plan.Reason);
        Vector3 foot = plan.Foot!.Value;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), deck.Edge, plan.Width, plan, StairKit.BlackMarble);
        run.DeckTop = (deck.Edge, deck.Up, deck.Height);
        StairStructures.Add(run);

        List<StructurePiece> laid = StairStructures.PiecesOf(run, world);
        int steps = laid.Count(p => p.Kind == StructurePieceKind.StairStep);
        Assert.True(steps > 20, $"only {steps} steps laid");
        int walking = laid.Count(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller);
        var zones = new[] { new Vector2s(0, 0), new Vector2s(0, -1) };
        var all = new HashSet<StairSupport.Walk>(zones.SelectMany(StructurePlans.LaidWalksNear));
        Assert.Equal(walking, all.Count);
        int painted = 0, held = 0;
        foreach (Vector2s zone in zones)
            { var (p, h) = WriteAndCheck(zone, plan.Cuts, StructurePlans.LaidWalksNear(zone)); painted += p; held += h; }
        // Every texel is checked against the rule above; the steps on supports over the flat are held off the ground.
        Assert.True(painted >= steps, $"only {painted} texels painted under {steps} steps ({held} under pieces held off the ground)");
    }

    /// <summary>A piece left out as buried in the ground over it is not laid: it has no walk to paint under
    /// (StructurePlans.LaidWalksNear), while its stored walking box still clears the vegetation on its walk
    /// (StructurePlans.WalksNear).</summary>
    [Fact]
    public void ABuriedPieceLeftOutHasNoLaidWalk()
    {
        _scope.WithWorld(new FlightWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        var run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan);
        Func<int, int, float> buried = (x, z) => Ground(x, z) + 1.5f;
        int walking = run.Pieces.Count(p => p.Kind != StructurePieceKind.StairSupport);
        StairStructures.Settle(run, buried);
        int left = run.Pieces.Count(p => p.Kind != StructurePieceKind.StairSupport);
        Assert.True(left < walking, "no walked piece left out as buried");
        StairStructures.Add(run);
        var zones = new HashSet<Vector2s>(run.Clearances.Select(b => ZoneSystem.GetZone(b.Centre)));
        // Every walk any zone paints under, once each.
        var laidWalks = new HashSet<(float, float, float)>(zones.SelectMany(StructurePlans.LaidWalksNear).Select(w => (w.Back.x, w.Back.y, w.Heading)));
        List<StructurePiece> laid = StairStructures.PiecesOf(run, WorldGenerator.instance!);
        var laidWalking = laid.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller).ToList();
        Assert.Equal(laidWalking.Count, laidWalks.Count);
        // Every stored walking box still clears its walk's vegetation, the buried ones' too.
        Assert.Equal(run.Clearances.Count, zones.SelectMany(StructurePlans.WalksNear).Distinct().Count());
    }
}
