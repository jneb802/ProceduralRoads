using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A location's built pieces are always in its <see cref="PlacedLocationShape.Body"/>, whether or not a box covers the landing;
/// only a mouth boulder, whose box overstates it, is left out where it covers the landing.
/// </summary>
public class BuiltPieceBodyTests
{
    private static readonly Vector2 Centre = new(100f, 200f);
    private static readonly LevelOp Flat = new(0f, 0f, 0f, 8f, false);

    private static PlacedLocationShape Shape(LocationRock rock, float rockRadius = 0f) =>
        PlacedLocationShape.Of(Centre, 0f, Flat, rockRadius, new List<LocationRock> { rock }, (_, _) => 10f, root: 10f);

    [Fact]
    public void ABuiltPieceWhoseBoxCoversAFlatEdgeLandingStaysInTheBodyAndIsKeptOffByTheWalker()
    {
        Vector2 landing = PlacedLocationShape.Of(Centre, 0f, Flat, 0f, null).Landing;
        // A wall 12 m long, 0.5 m thick, 4 m tall across the landing.
        var wall = new LocationRock(landing, 6f, 0.25f, 0f, 10f, 14f, "stone_wall_4x2", built: true);
        PlacedLocationShape shape = Shape(wall);
        Assert.Equal(landing, shape.Landing);
        Assert.Equal(wall, Assert.Single(shape.Body));
        // A road along the wall keeps its gap from it, and clear of it is accepted.
        Assert.Contains("built pieces", shape.Refusal(landing + new Vector2(0f, 1f), 1f, 1f));
        // Kept off by the walker's own body (rockMargin 1 m here, no gap past it): 1.25 m off the wall is clear.
        Assert.DoesNotContain("built pieces", shape.Refusal(landing + new Vector2(3f, 1.5f), 1f, 1f));
        Assert.Equal("", shape.Refusal(landing + new Vector2(0f, 6f), 1f, 1f));
    }

    /// <summary>A Location's built pieces are kept off at any height: a road does not end on its floor (a Mistlands guard tower's
    /// landing on its own blackmarble floor) nor under its roof; it ends beside them, on its levelled ground
    /// (PlacedLocationShape.Ends).</summary>
    [Fact]
    public void ALandingOnAFloorOrUnderARoofIsKeptOff()
    {
        Vector2 landing = PlacedLocationShape.Of(Centre, 0f, Flat, 0f, null).Landing;
        // A floor whose top is the ground it stands on, and a roof 3 m over it, both across the landing.
        var floor = new LocationRock(landing, 4f, 4f, 0f, 9.5f, 10f, "wood_floor", built: true);
        var roof = new LocationRock(landing, 4f, 4f, 0f, 13f, 13.5f, "wood_roof", built: true);
        foreach (LocationRock piece in new[] { floor, roof })
        {
            PlacedLocationShape shape = Shape(piece);
            Assert.Equal(piece, Assert.Single(shape.Body));
            Assert.Contains("built pieces", shape.Refusal(landing, 1f, 1f));
            Assert.Equal("", shape.Refusal(landing + new Vector2(0f, 5.1f), 1f, 1f));
        }
    }

    [Fact]
    public void ABoulderCoveringTheLandingRoundTheMouthIsStillDropped()
    {
        Vector2 landing = PlacedLocationShape.Of(Centre, 0f, Flat, 0f, null).Landing;
        var boulder = new LocationRock(landing, 4f, 4f, 0f, 10f, 14f, "rock2_mountain");
        PlacedLocationShape shape = Shape(boulder, rockRadius: 12f);
        Assert.Empty(shape.Body);
    }

    /// <summary>A Location's body is read only where its pieces can reach (PlacedLocationShape.NearBody, filed by cell): every
    /// refusal, its wording and the piece it names, is the one read over the whole body, for built pieces turned any way, boulders
    /// with and without their real tops, round the location and far off it, by a road's and a staircase's walkers and past the
    /// filing's reach.</summary>
    [Fact]
    public void ABodyReadOnlyWhereItsPiecesReachRefusesAsTheWholeBodyDoes()
    {
        var random = new System.Random(11);
        float R(float a, float b) => a + (float)random.NextDouble() * (b - a);
        var rocks = new List<LocationRock>();
        for (int i = 0; i < 60; i++)
        {
            var at = new Vector2(Centre.x + R(-30f, 30f), Centre.y + R(-30f, 30f));
            if (i % 3 == 0)
                rocks.Add(new LocationRock(at, R(0.2f, 4f), R(0.2f, 4f), R(0f, 360f), R(8f, 11f), R(11f, 15f), $"piece{i}", built: true));
            else if (i % 3 == 1)
                rocks.Add(new LocationRock(at, R(0.5f, 3f), R(0.5f, 3f), R(0f, 360f), R(8f, 11f), R(11f, 15f), $"boulder{i}"));
            else
            {
                int w = 1 + random.Next(6), h = 1 + random.Next(6);
                var top = new float[w * h];
                for (int k = 0; k < top.Length; k++) top[k] = k % 5 == 2 ? float.NaN : R(9f, 14f);
                rocks.Add(new LocationRock(at, w / 2f, h / 2f, 0f, 9f, 14f, $"topped{i}", top, Mathf.RoundToInt(at.x - w / 2f), Mathf.RoundToInt(at.y - h / 2f), w));
            }
        }
        PlacedLocationShape shape = PlacedLocationShape.Of(Centre, 0f, Flat, 40f, rocks, (x, z) => 10f + 0.05f * (x - Centre.x), root: 10f);
        Assert.True(shape.Body.Count > 30, $"{shape.Body.Count} pieces in the body");
        var walkers = new[] { (1f, 1f, float.NaN), (3.5f, 3.5f, 2.5f), (2f, 4f, 0.5f), (9f, 9f, float.NaN) };
        int refused = 0;
        for (int n = 0; n < 6000; n++)
        {
            var p = new Vector2(Centre.x + R(-50f, 50f), Centre.y + R(-50f, 50f));
            var (margin, rockMargin, bodyMargin) = walkers[n % walkers.Length];
            string filed = shape.Refusal(p, margin, rockMargin, bodyMargin);
            PlacedLocationShape.BodyUnfiledForTests = true;
            string whole;
            try { whole = shape.Refusal(p, margin, rockMargin, bodyMargin); }
            finally { PlacedLocationShape.BodyUnfiledForTests = false; }
            Assert.Equal(whole, filed);
            if (whole.Contains("built pieces") || whole.Contains("mouth's")) refused++;
        }
        Assert.InRange(refused, 300, 5700);
    }

    /// <summary>A rock's distance, with its yaw's cosine and sine worked once when it is made, is the same to the bit as turning
    /// each point into its frame afresh (<see cref="LocationRock.Local"/>), at every yaw and every side of it.</summary>
    [Fact]
    public void ARocksDistanceWithItsTurnWorkedOnceIsTheSameAsTurningEachPoint()
    {
        var random = new System.Random(20261207);
        for (int n = 0; n < 2000; n++)
        {
            float yaw = n < 8 ? n * 45f : (float)(random.NextDouble() * 720.0 - 360.0);
            var rock = new LocationRock(new Vector2((float)(random.NextDouble() * 400.0 - 200.0), (float)(random.NextDouble() * 400.0 - 200.0)),
                (float)(random.NextDouble() * 6.0), (float)(random.NextDouble() * 6.0), yaw, 0f, 5f);
            for (int k = 0; k < 20; k++)
            {
                var p = rock.At + new Vector2((float)(random.NextDouble() * 30.0 - 15.0), (float)(random.NextDouble() * 30.0 - 15.0));
                Vector2 local = LocationRock.Local(p - rock.At, rock.Yaw);
                float ex = Mathf.Max(System.Math.Abs(local.x) - rock.HalfX, 0f), ez = Mathf.Max(System.Math.Abs(local.y) - rock.HalfZ, 0f);
                Assert.Equal(Bits(Mathf.Sqrt(ex * ex + ez * ez)), Bits(rock.Distance(p)));
            }
        }
    }

    private static int Bits(float f) => System.BitConverter.ToInt32(System.BitConverter.GetBytes(f), 0);
}
