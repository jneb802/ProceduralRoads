using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>When the red light stands at a refused road's spot (RefusalBeam).</summary>
public sealed class RefusalBeamTests
{
    private static readonly Vector2 Spot = new(100f, 0f), Far = new(60f, 0f);

    [Fact]
    public void ItStandsOnceTheSpotHasHeldAndGoesWithTheRefusal()
    {
        var beam = new RefusalBeam();
        Assert.False(beam.Stands(Spot, Far, 0f));
        Assert.False(beam.Stands(Spot + new Vector2(3f, 0f), Far, 0.9f));
        Assert.True(beam.Stands(Spot + new Vector2(5f, 0f), Far, 1.1f)); // the same spot, looked at again
        Assert.False(beam.Stands(Spot + new Vector2(40f, 0f), Far, 1.2f)); // another spot
        Assert.False(beam.Stands(null, Far, 3f));
        Assert.False(beam.Stands(Spot, Far, 3.1f));
    }

    [Fact]
    public void ItNeverStandsWhereThePlayerIsAndDoesNotFlickerAtTheEdge()
    {
        var beam = new RefusalBeam();
        for (float now = 0f; now < 5f; now += 0.5f) Assert.False(beam.Stands(Spot, new Vector2(98f, 0f), now));
        Assert.False(beam.Stands(Spot, new Vector2(89f, 0f), 5f));
        Assert.True(beam.Stands(Spot, new Vector2(87f, 0f), 5.1f));
        Assert.True(beam.Stands(Spot, new Vector2(89f, 0f), 5.2f));
        Assert.False(beam.Stands(Spot, new Vector2(91f, 0f), 5.3f));
        Assert.False(beam.Stands(Spot, new Vector2(-185f, 0f), 6f));
    }

    [Theory]
    [InlineData(3f, false)]
    [InlineData(40f, true)]
    [InlineData(285f, false)]
    public void TheMessageSpeaksOfABeamOnlyWhereOneStands(float away, bool spoken) =>
        Assert.Equal(spoken, RoadExtensionMessages.ProtectedLandmark(new Vector2(0f, 0f), new Vector2(0f, away)).Message.Contains("red light"));

    [Fact]
    public void ASpotTooFarToGoRoundIsToldWithoutADistance()
    {
        RoadExtensionRefusal far = RoadExtensionMessages.TooSteep(new Vector2(0f, 0f), new Vector2(285f, 0f));
        Assert.Equal("The slope is too steep partway here. Lead the road around it.", far.Message);
        Assert.Equal(285f, far.DistanceMeters);
    }

    /// <summary>The places looked at near a refused spot all lie as far from it, apart from each other, the player's side first; and only where the ground or a road bars the spot.</summary>
    [Fact]
    public void PlacesNearARefusedSpotAreLookedAtFromThePlayersSide()
    {
        var spot = new Vector2(100f, 50f);
        foreach (float away in NearbySpots.Away)
        {
            List<Vector2> places = NearbySpots.Around(spot, away, viewer: new Vector2(80f, 50f));
            Assert.All(places, at => Assert.Equal(away, Vector2.Distance(at, spot), 3));
            Assert.All(places, at => Assert.DoesNotContain(places, other => other != at && Vector2.Distance(at, other) < 4f));
            Assert.Equal(100f - away, places[0].x, 3);
            Assert.Equal(100f + away, places[places.Count - 1].x, 3);
        }
        Assert.True(NearbySpots.MayHelp(RoadExtensionRefusalCode.TooSteep));
        Assert.False(NearbySpots.MayHelp(RoadExtensionRefusalCode.ExceedsMaxLength));
    }
}
