using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase is built in the kit its own pieces stand in (StairKit.ForPlan), not the kit its road's line guesses: the
/// staircase from (-9344, -792) to (-9224, -792) on one world turned south at (-9253, -804) through Black Forest and
/// Mountain and came out black marble. The game's own biome along the straight line between its ends is 26 % Mistlands (a
/// band 30 m wide at the Mistlands' edge, north of where it turned), under the 40 % that makes black marble: its kit was
/// judged over a line other than its own.
/// </summary>
public class StairKitOwnPiecesTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A face of 0.8 from 40 m at x = 0 to 64 m at x = 30: too steep for a flight straight up, so a staircase
    /// winds across it, off its road. Sea past 200 m. The biome is <see cref="Biome"/>. With <see cref="Ramp"/>, the ground
    /// climbs to the face's foot over the last 4 m before it at that grade.</summary>
    private sealed class FaceWorld : WorldGenerator
    {
        public Func<float, float, Heightmap.Biome> Biome = (x, z) => Heightmap.Biome.Mountain;
        public float Ramp, Rise = 12.8f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(wx * 0.8f, 0f, Rise) + Ramp * Mathf.Clamp(wx, -4f, 0f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome(wx, wy);
        public override int GetSeed() => 77;
    }

    public StairKitOwnPiecesTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>Its road straight up the face along z = 0, the Mistlands (or everything but them) a strip 2 m wide along
    /// the road alone: the road's line is all one biome, the staircase winding across the face mostly the other.</summary>
    [Theory]
    [InlineData(true, "stone")]
    [InlineData(false, "blackmarble")]
    public void AStaircaseIsBuiltInTheKitItsOwnPiecesStandInNotItsRoads(bool mistlandsAlongTheRoad, string kit)
    {
        var world = new FaceWorld();
        Heightmap.Biome along = mistlandsAlongTheRoad ? Heightmap.Biome.Mistlands : Heightmap.Biome.Mountain;
        Heightmap.Biome off = mistlandsAlongTheRoad ? Heightmap.Biome.Mountain : Heightmap.Biome.Mistlands;
        world.Biome = (x, z) => Mathf.Abs(z) < 1f ? along : off;
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (int x = -48; x <= 64; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)>();
        for (int x = 0; x < 24; x += 8) steps.Add((new Vector2(x, 0f), new Vector2(x + 8, 0f)));
        // The road's own line guesses the other kit.
        Assert.NotEqual(kit, StairKit.ForLine(path.GetRange(6, 4), (x, z) => world.GetBiome(x, z)).Name);

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);

        Assert.NotNull(spans);
        RoadStairSpan span = Assert.Single(spans!);
        var walked = span.Plan.Pieces.Where(p => p.Kind != StairPieceKind.Support).ToList();
        int offTheRoad = walked.Count(p => Mathf.Abs(p.Position.z) >= 1f);
        Assert.True(offTheRoad >= RoadBiome.Share * walked.Count && walked.Count - offTheRoad < RoadBiome.Share * walked.Count,
            $"{offTheRoad} of {walked.Count} walked pieces off the road's strip: the case needs the staircase mostly off it");
        Assert.Equal(kit, span.Kit.Name);
        // Laid in it, not only named so.
        Assert.Equal(kit, span.Plan.Kit);
        Assert.All(walked.Where(p => p.Kind == StairPieceKind.Stair), p => Assert.Equal(span.Kit.Stair, p.Prefab));
        Assert.Equal(1, RoadStairRuns.KitsRelaid);
    }

    /// <summary>A lay a kit's relay throws away is not counted: the feet started lower, lowered, carried down to a crossing's
    /// end and the aprons cut at them are those of the staircases laid, as many as the same staircases laid in their own kit
    /// at once, never the first lay's as well. The ground climbs to the face's foot steeper than the road may,
    /// so its staircase starts lower: set off from the ring at the road's end (RoadEndRing), a foot on level road has no
    /// apron cut against the face beside it.</summary>
    [Fact]
    public void ALayARelayThrowsAwayIsNotCounted()
    {
        var world = new FaceWorld { Ramp = 0.7f };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (int x = -48; x <= 64; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)>();
        for (int x = 0; x < 24; x += 8) steps.Add((new Vector2(x, 0f), new Vector2(x + 8, 0f)));
        (int startedLower, int lowered, int toEnds, int aprons, int relaid, string kit) Laid(Func<float, float, Heightmap.Biome> biome)
        {
            RoadNetworkGenerator.Reset();
            world.Biome = biome;
            RoadStairSpan span = Assert.Single(RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current)!);
            return (RoadStairRuns.FeetStartedLower, RoadStairRuns.FeetLowered, RoadStairRuns.FeetLoweredToEnds, RoadStairRuns.FootAprons,
                RoadStairRuns.KitsRelaid, span.Kit.Name);
        }
        var once = Laid((x, z) => Heightmap.Biome.Mountain);
        var relaid = Laid((x, z) => Mathf.Abs(z) < 1f ? Heightmap.Biome.Mistlands : Heightmap.Biome.Mountain);
        Assert.Equal((0, "stone"), (once.relaid, once.kit));
        Assert.Equal((1, "stone"), (relaid.relaid, relaid.kit));
        Assert.True(once.startedLower + once.lowered + once.toEnds + once.aprons > 0, "the case needs a foot started lower, lowered or an apron cut");
        Assert.Equal((once.startedLower, once.lowered, once.toEnds, once.aprons), (relaid.startedLower, relaid.lowered, relaid.toEnds, relaid.aprons));
    }

    /// <summary>A foot set off from its road's end's ring and lowered toward its road re-chooses its road's end at the lowered
    /// foot, as a foot searched down to its road does (RoadStairRuns.RingPast, Q-RINGFOOT:
    /// re-pick the ring, not carry the one it set off from along). The face's ramp case: the ring carried down with the 4 m foot
    /// lowered to (-0.6, 39, 0.6) stood the staircase in its own lane (every carried verdict refused it), so the lowering was
    /// dropped; re-chosen, the ring a radius out from the lowered foot, (-1.6, 2.1), keeps out of it and the foot stays lowered.</summary>
    [Fact]
    public void AFootLoweredToItsRoadReChoosesItsRoadsEndThere()
    {
        var world = new FaceWorld { Ramp = 0.7f, Rise = 24f };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (int x = -48; x <= 64; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)>();
        for (int x = 0; x < 24; x += 8) steps.Add((new Vector2(x, 0f), new Vector2(x + 8, 0f)));
        RoadStairSpan span = Assert.Single(RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current)!);
        StairPlan plan = span.Plan;
        Assert.True(plan.FootLowered > 0, "the foot's lowering was dropped");
        Assert.True(plan.Foot is Vector3 foot && plan.RingStart is Vector2 setOff && Vector2.Distance(setOff, new Vector2(foot.x, foot.z)) < 0.01f,
            $"set off from {plan.RingStart}, its foot at {plan.Foot}");
        RoadEndRing ring = Assert.IsType<RoadEndRing>(plan.Ring);
        // The ring's own rule allows the lowered foot's start, and nothing of the staircase stands in the ring or its lane.
        Assert.True(ring.Allows(plan.RingStart!.Value, plan.StartHeading, RoadStairRuns.Width), $"ring at {ring.Centre} does not allow the start");
        Assert.False(ring.Intrudes(plan, out string piece), piece);
        Assert.True(Vector2.Distance(ring.Centre, new Vector2(-1.6f, 2.1f)) < 0.2f, $"ring at {ring.Centre}");
    }

    /// <summary>The rule counts walked pieces only: a staircase's supports reach down and out to the ground, wherever that
    /// is, and are not where anyone walks.</summary>
    [Fact]
    public void AStaircasesKitCountsItsWalkedPiecesNotItsSupports()
    {
        var plan = new StairPlan();
        for (int i = 0; i < 6; i++) plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Position = new Vector3(2f * i, 0f, 0f) });
        for (int i = 0; i < 20; i++) plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Support, Position = new Vector3(2f * i, 0f, 50f) });
        Heightmap.Biome At(float x, float z) => z > 10f ? Heightmap.Biome.Mistlands : Heightmap.Biome.Mountain;

        Assert.Same(StairKit.Stone, StairKit.ForPlan(plan, At));
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Position = new Vector3(0f, 0f, 50f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Position = new Vector3(2f, 0f, 50f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Filler, Position = new Vector3(4f, 0f, 50f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Filler, Position = new Vector3(6f, 0f, 50f) });
        // 4 of 10 walked pieces in the Mistlands: black marble.
        Assert.Same(StairKit.BlackMarble, StairKit.ForPlan(plan, At));
    }

    /// <summary>
    /// A black marble road staircase with a location's rim just past its railing, clear of its walk and cuts but inside its
    /// parapet's reach: the lay reads it as its road's final check does (RoadStairRuns.OnKeptGround of its span,
    /// StairStructures.LocationRefusal) and lays another layout or none, never one the final check refuses for its parapet in
    /// the location. With that location its road's own destination, the lay lets it in, as
    /// the final check does.
    /// </summary>
    [Fact]
    public void AStaircaseWhoseParapetReachesALocationIsRefusedAsItIsLaidNotAtItsRoadsFinalCheck()
    {
        var world = new FaceWorld { Biome = (x, z) => Heightmap.Biome.Mistlands };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (int x = -48; x <= 64; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)>();
        for (int x = 0; x < 24; x += 8) steps.Add((new Vector2(x, 0f), new Vector2(x + 8, 0f)));
        RoadStairSpan span = Assert.Single(RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current)!);
        Assert.Equal("blackmarble", span.Kit.Name);
        StairRun RunOf(RoadStairSpan s) =>
            RoadNetworkGenerator.RunOf(path[s.FromIndex], path[s.ToIndex], s.Plan, s.Kit, atLocation: false, s.FromPoint, s.ToPoint, span: s);
        static Vector2 At(StructurePiece p) => new(p.Position.x, p.Position.z);
        static bool Walking(StructurePiece p) => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller;
        StairRun run = RunOf(span);
        List<StructurePiece> walking = run.Pieces.Where(Walking).ToList();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, StructureGround.Vertices(world, TestRecord.Current), new StairSupport.Shortfall(), false);
        // A rim just past a railing piece, outward from the walk: the walk and its cuts clear of it, the final check refusing it.
        RoadLocationProtection.Footprint? rim = null;
        foreach (StructurePiece p in dressed.Where(p => !Walking(p) && p.Kind != StructurePieceKind.StairSupport))
        {
            StructurePiece near = walking.OrderBy(w => (At(w) - At(p)).sqrMagnitude).First();
            Vector2 outward = (At(p) - At(near)).normalized;
            if (outward.sqrMagnitude < 0.5f) continue;
            var footprint = new RoadLocationProtection.Footprint(At(p) + outward * 2f, 1.6f);
            RoadLocationProtection.Set(new[] { footprint });
            if (!RoadStairRuns.OnKeptGround(span.Plan)
                && StairStructures.Refusal(run, world, out _, TestRecord.Current) is string refused && refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal))
            { rim = footprint; break; }
        }
        Assert.True(rim.HasValue, "no rim clear of the walk that the final check refuses");
        Assert.True(RoadStairRuns.OnKeptGround(span, path, world, TestRecord.Current));
        // The rim its road's own destination (the targets its road's final check reads, its PlannedPath's): the final check lets
        // the parapet into it, and so does the lay, reading the same targets (never stricter than the final check).
        // A location its road enters: one on the preload list.
        PlacedLocations.Preload(rim!.Value.Centre);
        var own = new RoadLocationProtection.Targets(null, rim!.Value.Centre);
        Assert.Null(StairStructures.LocationRefusal(run, new[] { own }, out _, dressed));
        Assert.False(RoadStairRuns.OnKeptGround(span, path, world, TestRecord.Current, own));
        PlacedLocations.Reset();

        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Set(new[] { rim!.Value });
        List<RoadStairSpan>? again = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        foreach (RoadStairSpan s in (again ?? new List<RoadStairSpan>()).Where(s => !s.Existing))
        {
            string? refused = StairStructures.Refusal(RunOf(s), world, out Vector2 at, TestRecord.Current);
            Assert.False(refused != null && refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal),
                FormattableString.Invariant($"laid, then refused at its road's final check at ({at.x:F1}, {at.y:F1}): {refused}"));
        }
        RoadLocationProtection.Reset();
    }
}
