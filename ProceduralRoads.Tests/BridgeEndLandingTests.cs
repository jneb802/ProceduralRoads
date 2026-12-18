using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A structure's end stairs: how many the bank takes is the one end owner's (<see cref="StructureEnds.Decide"/>: the stairs
/// whose foot sits nearest the ground the road arrives on, every kit's bridge, ford span and viaduct alike; docs/OWNERS.md,
/// "Decide a stair run has landed"), never a march that lays steps until one is in the dirt. Whether each step is carried
/// is terrain contact (docs/OWNERS.md, terrain contact: <see cref="SupportGraph.Against"/>): a step whose foot is over the
/// ground by more than the game's support growth (<see cref="SupportGraph.Reach"/>, 0.15 m) where its carrier stands is
/// carried; the support rule grounds a piece at the same height.
/// </summary>
public sealed class BridgeEndLandingTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public BridgeEndLandingTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); }
    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    /// <summary>The deck as built, and the first step's foot under it.</summary>
    private const float Deck = 34.9f, Foot = 33.9f;

    /// <summary>
    /// A 12 m bridge along x, its deck ends at x = -6 and 6, its deck at <see cref="Deck"/> (the water half a metre under it, as
    /// the railed kits' reference). The ground rises to the deck ends (32.9 m there); out from them, by the distance from the
    /// deck's centre, <see cref="Out"/> from x = 7 on (the first step's middle; its exit edge at 8), straight from 32.9 m at the
    /// deck end to it. Symmetric, so both ends are alike.
    /// </summary>
    private sealed class EndWorld : WorldGenerator
    {
        public Func<float, float, float> Out = (_, _) => Foot;

        public override float GetHeight(float wx, float wy)
        {
            float a = Mathf.Abs(wx);
            if (a <= 2f) return 28.9f;
            if (a < 6f) return 28.9f + (a - 2f);
            if (a < 7f) return Mathf.Lerp(32.9f, Out(7f, wy), a - 6f);
            return Out(a, wy);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 76;
    }

    private (RoadCrossing c, EndWorld w) Bridge(Func<float, float, float> outward)
    {
        var w = new EndWorld { Out = outward };
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-6f, 0f), new Vector2(6f, 0f), 28.9f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        Assert.Equal(Deck, BridgeLayout.DeckHeight(c, w), 3);
        return (c, w);
    }

    /// <summary>The natural end stairs' steps at both ends (StructureEnds.Natural, which the network plans by).</summary>
    private static (int near, int far) NaturalSteps(RoadCrossing c, WorldGenerator w)
    {
        var (near, far) = StructureEnds.Natural(c, w, TestRecord.Current);
        return (near.Steps, far.Steps);
    }


    /// <summary>
    /// The ground out from the deck ends lower than the first step's foot by <paramref name="below"/>, everywhere (under its
    /// middle and all along its exit edge). The end owner gives one stair at every depth here: its foot is the nearest the
    /// road arriving (within a walker's step of it, <see cref="StairLayout.Walkable"/>), and a second stair would stand its
    /// foot most of a rise in the ground. Whether that one
    /// step is carried is terrain contact: within the growth (0.14 m) it stands on no carrier and the support rule grounds a black marble stair standing there; past it (0.16 m, 0.19 m) the support rule
    /// grounds no stair there. No kit lays an end's steps; a deck flight does.
    /// </summary>
    [Theory]
    [InlineData(0.14f, true)]
    [InlineData(0.16f, false)]
    [InlineData(0.19f, false)]
    public void OneStairMeetsTheGroundAndIsCarriedOnlyPastTheSupportGrowth(float below, bool grounded)
    {
        float ground = Foot - below;
        var (c, w) = Bridge((_, _) => ground);
        Assert.True(StairLayout.Walkable(Foot, ground), "the foot is within a walker's step of the ground");
        Assert.Equal((1, 1), NaturalSteps(c, w));

        // The support rule: a black marble stair (its box from its foot) standing alone at the foot.
        var stair = new StructurePiece { Kind = StructurePieceKind.Stair, Prefab = DvergrViaduct.StepPrefab, Position = new Vector3(7f, Foot, 0f), YawDegrees = 90f };
        ViaductSupport.Held held = Assert.Single(StairSupport.Holding(new List<StructurePiece> { stair }, (_, _) => ground));
        Assert.Equal(grounded ? SupportGraph.Marble.Max : 0f, held.Support);
    }

    /// <summary>
    /// The first step's middle on the ground, the ground beyond 0.16 m under its foot (within a walker's step, past the support
    /// growth): the end owner meets the road arriving there with the one stair (the end march of before, reading terrain contact
    /// at the exit edge, laid a second stair a metre down into the bank).
    /// </summary>
    [Fact]
    public void AnEndWhoseFootIsAWalkersStepOverTheGroundTakesNoSecondStair()
    {
        var (c, w) = Bridge((a, _) => a <= 8f ? Mathf.Lerp(Foot, Foot - 0.16f, a - 7f) : Foot - 0.16f);
        Assert.Equal((1, 1), NaturalSteps(c, w));
    }

    /// <summary>
    /// Each lane's exit edge on the ground at its corners (0.05 m under the foot) but dipping between them, to 0.30 m under it at
    /// the lane's middle: the end owner reads the road's arrival along the end's line (one stair).
    /// Whether a walker steps off its edge onto the ground there is the walk-onto owner's
    /// (StructureEnds.WalksOntoItsRoad, on the finished ground), not a count of stairs.
    /// </summary>
    [Fact]
    public void AnExitEdgeDippingBetweenItsCornersDoesNotAddAStair()
    {
        float Edge(float z) => Foot - 0.05f - 0.25f * Mathf.Max(0f, 1f - Mathf.Abs(Mathf.Abs(z) - 1f));
        var (c, w) = Bridge((a, z) => a <= 8f ? Mathf.Lerp(Foot, Edge(z), a - 7f) : Edge(z));
        Assert.Equal((1, 1), NaturalSteps(c, w));
    }
}
