using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A 4 m staircase's turn wider than square (157.5 degrees, a square turn and 67.5 more at a join) made of fillers alone, as
/// generation laid it on a flight off a viaduct's deck: the landing's floors (yaw 157.5), a 2 x 1 block (67.5), a floor turned
/// 67.5 off the square (247.5), the square's two floors (315), then the two stairs of the next row side by side (135) down. Its
/// outer side, from the landing's far corner round the fillers to the stairs' outer top corner (4.4 m across), stood bare in
/// game: the wedge's closing (StairRailing.CloseWedges) skipped every pair it tried there. It is closed post to post round the
/// fillers' outer corners; the turn's inner side, where the walk goes round, stays open.
/// </summary>
public sealed class WideUTurnRailingTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    private static StructurePiece Piece(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    /// <summary>The turn's ten walking pieces as laid (read in game from the zone's plan).</summary>
    private static StairRun Turn(StairKit? kit = null)
    {
        kit ??= StairKit.Stone;
        string floor = kit.Floor, stair = kit.Stair, filler2x1 = kit == StairKit.Stone ? "stone_wall_2x1" : "blackmarble_2x1x1";
        var run = new StairRun { From = new Vector2(5693.05f, 3263.87f), To = new Vector2(5663.74f, 3248.26f), Width = 4f, Kit = kit };
        const StructurePieceKind Floor = StructurePieceKind.StairFloor, Filler = StructurePieceKind.StairFiller, Step = StructurePieceKind.StairStep;
        run.Pieces.AddRange(new[]
        {
            Piece(Floor, floor, 5659.27051f, 50.7589264f, 3252.832f, 157.5f),
            Piece(Floor, floor, 5661.118f, 50.7589264f, 3253.59717f, 157.5f),
            Piece(Floor, floor, 5658.50537f, 50.7589264f, 3254.67969f, 157.5f),
            Piece(Floor, floor, 5660.353f, 50.7589264f, 3255.44482f, 157.5f),
            Piece(Filler, filler2x1, 5661.73828f, 50.7589264f, 3256.019f, 67.5f),
            Piece(Filler, floor, 5662.42432f, 50.7589264f, 3254.47021f, 315f),
            Piece(Filler, floor, 5663.83838f, 50.7589264f, 3255.88452f, 315f),
            Piece(Filler, floor, 5663.124f, 50.7589264f, 3256.59326f, 247.5f),
            Piece(Step, stair, 5663.83838f, 50.2589264f, 3253.05615f, 135f),
            Piece(Step, stair, 5665.25244f, 50.2589264f, 3254.47021f, 135f),
        });
        return run;
    }

    /// <summary>The ground as the flight's cut left it round the turn: at the walk (51.26) less a few centimetres.</summary>
    private static float Ground(int x, int z) => 51.1f;

    private static List<StructurePiece> Dress(StairRun run)
    {
        Func<float, float, float> natural = (x, z) => BuriedPieces.MeshHeight(x, z, Ground);
        return StairGallery.Dress(run, natural, Ground, new StairSupport.Shortfall(), null);
    }

    /// <summary>The landing's far corner post and the stairs' outer top post the bare side ran between, as laid in game.</summary>
    private static readonly Vector2 LandingCorner = new(5660.89f, 3256.75f), StairsCorner = new(5665.25f, 3255.88f);

    /// <summary>Points just outside the fillers' outer edge (0.3 m out), from the landing's corner round to the stairs'.</summary>
    private static readonly Vector2[] OuterEdge =
    {
        new(5661.62f, 3257.46f), new(5662.68f, 3257.81f), new(5663.38f, 3257.81f), new(5664.09f, 3257.10f), new(5664.80f, 3256.39f),
    };

    private static IEnumerable<StructurePiece> TopRails(List<StructurePiece> dressed) =>
        dressed.Where(p => p.Kind == StructurePieceKind.Beam && FloatBits.Abs(p.Position.y - 52.26f) < 0.1f);

    /// <summary>The rail's 2D segment (its prefab's length along its local x, as laid by Level).</summary>
    private static (Vector2 a, Vector2 b) Segment(StructurePiece rail)
    {
        float half = rail.Prefab == StairRailing.ShortRailPrefab ? 0.5f : 1f;
        Vector2 at = new(rail.Position.x, rail.Position.z), along = StairLayout.Right(rail.YawDegrees);
        return (at - along * half, at + along * half);
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 d = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, d) / Mathf.Max(d.sqrMagnitude, 1e-6f));
        return Vector2.Distance(p, a + d * t);
    }

    [Fact]
    public void TheTurnsOuterSideIsRailedRoundItsFillers()
    {
        List<StructurePiece> dressed = Dress(Turn());
        var rails = TopRails(dressed).Select(Segment).ToList();
        var bare = OuterEdge.Where(p => !rails.Any(r => DistanceToSegment(p, r.a, r.b) < 0.6f)).ToList();
        Assert.True(bare.Count == 0, $"{bare.Count} of {OuterEdge.Length} points by the turn's outer side have no rail within 0.6 m: "
            + string.Join("; ", bare.Select(p => $"({p.x:F2}, {p.y:F2})")));
        // Its two ends' posts stand where they did.
        var posts = dressed.Where(p => p.Kind == StructurePieceKind.Post).Select(p => new Vector2(p.Position.x, p.Position.z)).ToList();
        Assert.Contains(posts, p => Vector2.Distance(p, LandingCorner) < 0.1f);
        Assert.Contains(posts, p => Vector2.Distance(p, StairsCorner) < 0.1f);
    }

    [Fact]
    public void TheTurnsInnerSideStaysOpen()
    {
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
        {
            StairRun run = Turn(kit: kit);
            List<string> inWalk = StairGalleryTests.InTheWalk(run, Dress(run));
            Assert.True(inWalk.Count == 0, $"{kit.Name}: {inWalk.Count} in the walk: " + string.Join("; ", inWalk));
        }
        // BlackMarble parapet also guards every outer edge point with zero wooden posts/rails.
        List<StructurePiece> bmDressed = Dress(Turn(kit: StairKit.BlackMarble));
        Assert.DoesNotContain(bmDressed, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        var parapets = bmDressed.Where(p => p.Kind == StructurePieceKind.Beam && p.Position.y >= 51.2f).Select(Segment).ToList();
        Assert.All(OuterEdge, p => Assert.True(parapets.Any(r => DistanceToSegment(p, r.a, r.b) < 0.85f), $"outer edge ({p.x:F2}, {p.y:F2}) unguarded by parapet"));
    }
}
