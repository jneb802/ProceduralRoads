using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>An approach staircase's end at a Location with an entrance: held inward toward the entrance heading and doorway
/// (RoadStairRuns.IntoTheEntrance, StairLayout.DoorArrivalSteps); on the Location's levelled-area fallback, refused where it
/// would end beside an entrance's mouth instead of on its landing (PlacedLocation.BesideAMouth); stopped at the outer rim of
/// a flat landing outside the door forecourt (PlacedLocationShape.StairDoorSetback) without trenching across a sunk-pit cave's
/// snow apron, while roads may still walk up to the door and narrow cliffside shelves stay reachable.</summary>
public sealed class EntranceApproachEndTests : IDisposable
{
    private static readonly Vector2 Centre = new(-2883.2f, -4155.8f);
    private const float Yaw = 336f, Level = 50f;
    private static readonly LevelOp Flat = new(0f, 0f, -2f, 8f, false, 12f);
    private static float Ground(float x, float z) => Level;

    private readonly ITestOutputHelper _out;
    private readonly ValheimWorldScope _scope = new();

    public EntranceApproachEndTests(ITestOutputHelper output)
    {
        _out = output;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadLocationProtection.Reset();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadLocationProtection.Reset();
        _scope.Dispose();
    }

    private static PlacedLocationShape Entrance() => PlacedLocationShape.Of(Centre, Yaw, Flat, 0f, null, prefab: "Crypt4", entrance: 0);

    private static PlacedLocationShape LevelledArea() =>
        PlacedLocationShape.Of(Centre, Yaw, Flat, 0f, null, Ground, root: Level, prefab: "Crypt4", bodyKnown: true, levelledArea: true);

    /// <summary>Held to the entrance's heading in: straight in at its door, back along its front (the crypt's door faces out
    /// on the Location's turn); the Location's fallback, with no door of its own, has none and is faced into its centre.</summary>
    [Fact]
    public void AnApproachEndIsHeldToItsEntrancesHeadingNotTheLocationsCentre()
    {
        PlacedLocationShape entrance = Entrance();
        Assert.NotNull(entrance.Door);
        float? heading = RoadStairRuns.IntoTheEntrance(entrance);
        Assert.NotNull(heading);
        Assert.Equal(StairLayout.Wrap(StairLayout.Bearing(new Vector2(0f, 0f), entrance.Front) + 180f), heading!.Value, 3);
        Assert.Null(RoadStairRuns.IntoTheEntrance(LevelledArea()));
    }

    /// <summary>A staircase on the levelled-area fallback ending beside the entrance's mouth (within the reach of its door
    /// landing, off its way in) is refused; one ending on the entrance's landing, or away from every mouth, or onto the entrance
    /// itself, is not refused by it.</summary>
    [Fact]
    public void ALevelledAreaArrivalBesideAnEntrancesMouthIsRefused()
    {
        PlacedLocationShape entrance = Entrance(), area = LevelledArea();
        Assert.True(area.LevelledArea);
        var placed = new PlacedLocation { Ground = Ground, Shape = area, Entrances = new[] { entrance }, Fallback = area };
        Vector2 door = entrance.Door!.Value, side = new(entrance.Front.y, -entrance.Front.x);
        // Beside the mouth: 5 m to the door landing's side (in game the end stood 8 m to the side of the way in, 6-8 m off it).
        string? beside = placed.BesideAMouth(area, door + side * 5f);
        Assert.NotNull(beside);
        Assert.StartsWith(PlacedLocation.BesideAMouthRefusal, beside);
        Assert.NotNull(placed.BesideAMouth(area, door - side * 5f + entrance.Front * 1f));
        // On the entrance's landing and its way in, and far from the mouth: not refused by it.
        Assert.Null(placed.BesideAMouth(area, door));
        Assert.Null(placed.BesideAMouth(area, door + entrance.Front * 3f));
        Assert.Null(placed.BesideAMouth(area, door + side * (RoadNetworkGenerator.LandingReach + 1f)));
        // Arriving on the entrance itself: never this refusal.
        Assert.Null(placed.BesideAMouth(entrance, door + side * 5f));
    }

    /// <summary>A sunk-pit mountain cave (MountainCave02, pit &gt; 0) with a flat snow apron in front of its mouth: an ascending
    /// staircase approaching from below and to the side must NOT trench through the flat snow apron (RaisedLandingWalk.clear),
    /// must stop at the outer rim leaving a clear forecourt in front of the door, and its top flight must face strictly inward
    /// toward the doorway (never exiting parallel past the cave mouth).</summary>
    [Fact]
    public void ASunkPitCaveApproachDoesNotTrenchItsSnowApronAndFacesInwardTowardTheDoor()
    {
        // MountainCave02 centred at (0, 0), yaw 253 -> Front points roughly west (-x), door at ~5.8 m from centre.
        const float caveYaw = 253f, apronY = 164f;
        var ops = new List<LevelOp> { new(0f, 0f, -2.5f, 3f, false, 2f) };
        PlacedLocationShape probe = PlacedLocationShape.Of(new Vector2(0f, 0f), caveYaw, ops[0], 0f, null, prefab: "MountainCave02", entrance: 0);
        Vector2 door = probe.Door!.Value, front = probe.Front, side = new(front.y, -front.x);

        // Flat snow apron 7 m out in front of the door and +-6 m sideways, sloping down at 0.45 to a flat bench at 158 m.
        float SnowGround(float x, float z)
        {
            Vector2 d = new Vector2(x, z) - door;
            float outFront = Vector2.Dot(d, front);
            float across = Mathf.Abs(Vector2.Dot(d, side));
            float off = Mathf.Max(0f, Mathf.Max(outFront - 6.5f, across - 6f));
            return apronY - Mathf.Min(6f, off * 0.45f);
        }

        PlacedLocationShape shape = PlacedLocationShape.Of(new Vector2(0f, 0f), caveYaw, ops[0], 0f, null, SnowGround, root: apronY,
            prefab: "MountainCave02", entrance: 0, bodyKnown: true);
        Assert.True(shape.Pit > 0f);
        Assert.NotNull(shape.Door);

        // Road approaches from below and off to the side of the snow apron (mirroring a hillside approach).
        Vector2 roadEnd = door + front * 22f + side * 6f;
        Vector2 roadBack = roadEnd + front * 16f + side * 6f;
        float arriving = StairLayout.Bearing(roadBack, roadEnd);
        var request = new LocationApproachRequest
        {
            Centre = new Vector2(0f, 0f),
            RoadEnd = roadEnd,
            RoadHeight = SnowGround(roadEnd.x, roadEnd.y),
            Arriving = arriving,
            RoadTail = new List<Vector2> { roadBack, roadEnd },
        };

        RoadStairSpan? span = RoadStairRuns.PlanPlacedLocationApproach(request, caveYaw, ops, TestLattice.Of(SnowGround),
            (_, _) => Heightmap.Biome.Mountain, 77, out string why, TestRecord.Current, root: apronY, placed: shape);
        Assert.True(span != null, why);

        PlacedLocationShape.LandingRegion landing = shape.ConnectedLanding(SnowGround, PlacedLocationShape.LevelGroundClearance);
        var walk = RoadStairRuns.RaisedLandingWalk(span!.Plan, landing);
        Vector2 top = RoadStairRuns.TopOf(span.Plan);
        float distDoor = Vector2.Distance(top, door);
        float entranceHeading = RoadStairRuns.IntoTheEntrance(shape)!.Value;
        float towardDoor = StairLayout.Bearing(top, door);
        _out.WriteLine(FormattableString.Invariant(
            $"cave top=({top.x:F1},{top.y:F1}) distDoor={distDoor:F2} heading={span.Plan.EndHeading:F1} entrance={entranceHeading:F1} toward={towardDoor:F1} clear={walk.clear} arrival={walk.arrival}"));

        // Zero trenching across the flat snow apron.
        Assert.True(walk.clear, "staircase trenched across the cave's flat snow apron");
        // Stops outside the doorstep forecourt.
        Assert.True(distDoor >= PlacedLocationShape.StairDoorSetback - StairLayout.PieceRun - 0.05f,
            FormattableString.Invariant($"top ended only {distDoor:F2} m from the cave door"));
        // Top flight faces strictly inward toward the cave mouth (not parallel past it).
        Assert.True(StairLayout.ArrivalHeld(span.Plan.EndHeading, entranceHeading, StairLayout.DoorArrivalSteps),
            FormattableString.Invariant($"top heading {span.Plan.EndHeading:F1} not inward toward entrance {entranceHeading:F1}"));
        Assert.True(StairLayout.ArrivalHeld(span.Plan.EndHeading, towardDoor, StairLayout.DoorArrivalSteps),
            FormattableString.Invariant($"top heading {span.Plan.EndHeading:F1} not facing toward door {towardDoor:F1}"));
    }

    /// <summary>A cabin terrace (AbandonedLogCabin04) with a flat snow apron in front of its door and cabin walls: a
    /// staircase stops at the outer rim of the flat terrace leaving a clear forecourt yard in front of the door/walls and faces
    /// inward toward the doorway, while a road (PlacedLocationShape.Ends) may still walk right up to the door.</summary>
    [Fact]
    public void ACabinTerraceStaircaseStopsAtTheLandingRimLeavingAForecourtWhileARoadMayReachTheDoor()
    {
        const float cabinYaw = 90f, terraceY = 242f;
        var ops = new List<LevelOp> { new(0f, 0f, 0f, 5f, false, 3f) };
        // Cabin walls as built pieces occupying [-3.0, 3.0] x [-3.0, 3.0] around cabin centre.
        var cabinBody = new List<LocationRock>
        {
            new(new Vector2(0f, 0f), 3.0f, 3.0f, cabinYaw, terraceY, terraceY + 5f, "wood_wall_log", built: true),
        };
        PlacedLocationShape probe = PlacedLocationShape.Of(new Vector2(0f, 0f), cabinYaw, ops[0], 0f, cabinBody, prefab: "AbandonedLogCabin04", entrance: 0, bodyKnown: true);
        Vector2 door = probe.Door!.Value, front = probe.Front, side = new(front.y, -front.x);

        // Flat snow terrace extending 6 m in front of the cabin door (and +-2.5 m sideways, so Door is within LipReach of the side
        // lip for roads), then sloping cleanly at 0.45 down to a bench at 236 m.
        float TerraceGround(float x, float z)
        {
            Vector2 d = new Vector2(x, z) - door;
            float outFront = Vector2.Dot(d, front);
            float across = Mathf.Abs(Vector2.Dot(d, side));
            float off = Mathf.Max(0f, Mathf.Max(outFront - 6.0f, across - 2.5f));
            return terraceY - Mathf.Min(6f, off * 0.45f);
        }

        PlacedLocationShape shape = PlacedLocationShape.Of(new Vector2(0f, 0f), cabinYaw, ops[0], 0f, cabinBody, TerraceGround, root: terraceY,
            prefab: "AbandonedLogCabin04", entrance: 0, bodyKnown: true);
        Vector2 roadEnd = door + front * 22f;
        Vector2 roadBack = roadEnd + front * 16f;

        // Road ends (PlacedLocationShape.Ends, as RoadLocationEntry.Plan calls it) are not held back from the door.
        var roadEnds = shape.Ends(TerraceGround, roadEnd, RoadLocationEntry.InsideReach(RoadConstants.RoadWidth) + RoadLocationEntry.EndSlack, 3,
            PlacedLocationShape.Walker.Road(RoadConstants.RoadWidth).BodyMargin);
        Assert.NotEmpty(roadEnds);
        Assert.True(roadEnds.Exists(e => Vector2.Distance(e.at, door) < PlacedLocationShape.StairDoorSetback),
            "roads should still be allowed to walk right up to the cabin door");

        // Staircase entrance aims stop at the outer rim outside the door forecourt.
        var stairAims = shape.EntranceAims(TerraceGround, roadEnd, PlacedLocationShape.LevelGroundClearance, 3, forecourt: true, out bool hasForecourtRim);
        Assert.True(hasForecourtRim);
        Assert.All(stairAims, a => Assert.True(Vector2.Distance(a.at, door) >= PlacedLocationShape.StairDoorSetback - 0.01f,
            FormattableString.Invariant($"stair aim {a.at} only {Vector2.Distance(a.at, door):F2} m from door")));

        var request = new LocationApproachRequest
        {
            Centre = new Vector2(0f, 0f),
            RoadEnd = roadEnd,
            RoadHeight = TerraceGround(roadEnd.x, roadEnd.y),
            Arriving = StairLayout.Bearing(roadBack, roadEnd),
            RoadTail = new List<Vector2> { roadBack, roadEnd },
        };
        RoadStairSpan? span = RoadStairRuns.PlanPlacedLocationApproach(request, cabinYaw, ops, TestLattice.Of(TerraceGround),
            (_, _) => Heightmap.Biome.Mountain, 77, out string why, TestRecord.Current, rocks: cabinBody, root: terraceY, placed: shape);
        Assert.True(span != null, why);

        Vector2 top = RoadStairRuns.TopOf(span!.Plan);
        float distDoor = Vector2.Distance(top, door);
        float distCentre = Vector2.Distance(top, new Vector2(0f, 0f));
        _out.WriteLine(FormattableString.Invariant(
            $"cabin top=({top.x:F1},{top.y:F1}) distDoor={distDoor:F2} distCentre={distCentre:F2} heading={span.Plan.EndHeading:F1}"));

        // Stair top stops at the terrace rim well clear of the doorway and wooden walls (never 5.9 m from cabin centre).
        Assert.True(distDoor >= PlacedLocationShape.StairDoorSetback - 0.5f,
            FormattableString.Invariant($"stair top marched across the terrace to {distDoor:F2} m from the door ({distCentre:F2} m from cabin centre)"));
        Assert.True(distDoor <= RoadNetworkGenerator.LandingReach,
            FormattableString.Invariant($"stair top {distDoor:F2} m from door is beyond LandingReach"));
        Assert.True(StairLayout.ArrivalHeld(span.Plan.EndHeading, RoadStairRuns.IntoTheEntrance(shape)!.Value, StairLayout.DoorArrivalSteps));
    }

    /// <summary>Guardrail: a narrow cliffside entrance whose flat shelf does not extend past StairDoorSetback falls back
    /// cleanly to standard entrance aims and remains reachable by an approach staircase.</summary>
    [Fact]
    public void ANarrowCliffsideEntranceWithNoOuterRimFallsBackAndStaysReachable()
    {
        const float caveYaw = 180f, shelfY = 160f;
        var ops = new List<LevelOp> { new(0f, 0f, -2f, 3f, false, 2f) };
        PlacedLocationShape probe = PlacedLocationShape.Of(new Vector2(0f, 0f), caveYaw, ops[0], 0f, null, prefab: "MountainCave02", entrance: 0);
        Vector2 door = probe.Door!.Value, front = probe.Front, side = new(front.y, -front.x);

        // Tiny 2 m shelf right in front of the door before sloping down at 0.45 to a bench at 154 m.
        float CliffGround(float x, float z)
        {
            Vector2 d = new Vector2(x, z) - door;
            float outFront = Vector2.Dot(d, front);
            float across = Mathf.Abs(Vector2.Dot(d, side));
            float off = Mathf.Max(0f, Mathf.Max(outFront - 2.0f, across - 2.5f));
            return shelfY - Mathf.Min(6f, off * 0.45f);
        }

        PlacedLocationShape shape = PlacedLocationShape.Of(new Vector2(0f, 0f), caveYaw, ops[0], 0f, null, CliffGround, root: shelfY,
            prefab: "MountainCave02", entrance: 0, bodyKnown: true);
        Vector2 roadEnd = door + front * 18f;
        Vector2 roadBack = roadEnd + front * 14f;

        var aims = shape.EntranceAims(CliffGround, roadEnd, PlacedLocationShape.LevelGroundClearance, 3, forecourt: true, out bool hasForecourtRim);
        Assert.False(hasForecourtRim);
        Assert.NotEmpty(aims);

        var request = new LocationApproachRequest
        {
            Centre = new Vector2(0f, 0f),
            RoadEnd = roadEnd,
            RoadHeight = CliffGround(roadEnd.x, roadEnd.y),
            Arriving = StairLayout.Bearing(roadBack, roadEnd),
            RoadTail = new List<Vector2> { roadBack, roadEnd },
        };
        RoadStairSpan? span = RoadStairRuns.PlanPlacedLocationApproach(request, caveYaw, ops, TestLattice.Of(CliffGround),
            (_, _) => Heightmap.Biome.Mountain, 77, out string why, TestRecord.Current, root: shelfY, placed: shape);
        Assert.True(span != null, why);
    }
}
