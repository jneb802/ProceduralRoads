using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>Two 4 m staircases with small turns off floor rows, as the search laid them on generated worlds (the offline
/// bench, Fixtures/wide-turn-railing-*.txt: the site's ends, kit and width, the laid pieces, the layout's own cuts and the raw
/// ground's vertices round it). Dressed on the ground as generation leaves it (the raw ground lowered by the layout's own cuts,
/// RoadTerrainModifier.GroundAfterCuts, the terrain writer's), no rail or post stands in the walk and every piece is held.
/// Dressed on the raw ground, without its cuts, a floor of a turn's row (and its wedge filler) is wholly in the ground and left
/// out, and the floor beside it, once railed along the lane line in the walk, is walked on across onto the ground there (a
/// 4 m row's lane left out buried leaves no rail or post down its middle).</summary>
public sealed class WideTurnRailingTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    private sealed class Site
    {
        public StairKit Kit = StairKit.Stone;
        public float Width;
        public Vector2 A, B;
        public StairPlan Plan = new() { Reached = true };
        public int X0, Z0;
        public readonly List<float[]> Rows = new();
        public float Raw(int x, int z) => Rows[z - Z0][x - X0];
    }

    private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static Site Read(string name)
    {
        var site = new Site();
        foreach (string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))
        {
            string[] f = line.Split(' ');
            switch (f[0])
            {
                case "site":
                    site.Kit = StairKit.Named(f[1]) ?? StairKit.Stone; site.Width = F(f[2]);
                    site.A = new Vector2(F(f[3]), F(f[4])); site.B = new Vector2(F(f[5]), F(f[6]));
                    site.Plan.Kit = site.Kit.Name; site.Plan.Width = site.Width;
                    break;
                case "piece":
                    site.Plan.Pieces.Add(new StairPiece { Kind = (StairPieceKind)Enum.Parse(typeof(StairPieceKind), f[1]), Prefab = f[2],
                        Position = new Vector3(F(f[3]), F(f[4]), F(f[5])), YawDegrees = F(f[6]) });
                    break;
                case "cut": site.Plan.Cuts.Add(new Vector3(F(f[1]), F(f[2]), F(f[3]))); break;
                case "window": site.X0 = int.Parse(f[1], CultureInfo.InvariantCulture); site.Z0 = int.Parse(f[2], CultureInfo.InvariantCulture); break;
                case "row": site.Rows.Add(f.Skip(1).Select(F).ToArray()); break;
            }
        }
        return site;
    }

    private static (List<string> inWalk, StairSupport.Shortfall shortfall, int dressed) Dress(Site site, bool cuts)
    {
        Func<int, int, float> finished = cuts ? (x, z) => RoadTerrainModifier.GroundAfterCuts(site.Raw(x, z), site.Plan.Cuts, x, z) : site.Raw;
        Func<float, float, float> natural = (x, z) => BuriedPieces.MeshHeight(x, z, finished);
        StairRun run = StairRun.FromPlan(site.A, site.B, site.Width, site.Plan, site.Kit);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairGallery.Dress(run, natural, finished, shortfall, null);
        return (StairGalleryTests.InTheWalk(run, dressed), shortfall, dressed.Count);
    }

    [Theory]
    [InlineData("wide-turn-railing-a.txt")]
    [InlineData("wide-turn-railing-b.txt")]
    public void OnItsCutGroundNoRailStandsInTheWalk(string name)
    {
        var (inWalk, shortfall, dressed) = Dress(Read(name), cuts: true);
        Assert.True(dressed > 0, "nothing dressed");
        Assert.True(inWalk.Count == 0, $"{inWalk.Count} in the walk: " + string.Join("; ", inWalk));
        Assert.Empty(shortfall.Unheld);
        Assert.Empty(shortfall.Falling);
    }

    [Theory]
    [InlineData("wide-turn-railing-a.txt")]
    [InlineData("wide-turn-railing-b.txt")]
    public void OnTheRawGroundABuriedFloorLeavesNoRailInTheWalk(string name)
    {
        Site site = Read(name);
        var (inWalk, _, _) = Dress(site, cuts: false);
        Assert.True(inWalk.Count == 0, $"{inWalk.Count} in the walk: " + string.Join("; ", inWalk));
        // A floor of the turn's row is left out buried there: the case stands.
        StairRun run = StairRun.FromPlan(site.A, site.B, site.Width, site.Plan, site.Kit);
        List<StructurePiece> dressed = StairGallery.Dress(run, (x, z) => BuriedPieces.MeshHeight(x, z, site.Raw), site.Raw, new StairSupport.Shortfall(), null);
        Assert.Contains(run.Pieces, p => p.Kind == StructurePieceKind.StairFloor && !dressed.Exists(d => d.Kind == StructurePieceKind.StairFloor && d.Position == p.Position));
    }

    /// <summary>
    /// A 4 m flight arrives heading 225 onto a 4x4 square landing,
    /// leaves the square's left side (135) and turns 22.5 right onto 157.5 via stone_wall_2x1 / blackmarble_2x1x1 filler wedges.
    /// CloseWedges must close the ~1.56 m outer wedge gap between the square landing's near corner (-4113.26, 4384.42) and the
    /// departing flight's back corner (-4112.39, 4383.12), in both wooden railing and black-marble parapet kits, without
    /// intruding into the walk.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnSTurnOffASquareLandingClosesItsFillerWedge(bool parapet)
    {
        StairKit kit = parapet ? StairKit.BlackMarble : StairKit.Stone;
        string stair = kit.Stair, floor = kit.Floor, filler = parapet ? "blackmarble_2x1x1" : "stone_wall_2x1";
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairStep, Prefab = stair, Position = new Vector3(-4113.257f, 95.115f, 4385.830f), YawDegrees = 45f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = stair, Position = new Vector3(-4114.671f, 95.115f, 4387.244f), YawDegrees = 45f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = floor, Position = new Vector3(-4114.671f, 95.615f, 4384.416f), YawDegrees = 225f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = floor, Position = new Vector3(-4116.085f, 95.615f, 4385.830f), YawDegrees = 225f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = floor, Position = new Vector3(-4116.085f, 95.615f, 4383.002f), YawDegrees = 225f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = floor, Position = new Vector3(-4117.499f, 95.615f, 4384.416f), YawDegrees = 225f },
            new() { Kind = StructurePieceKind.StairFiller, Prefab = filler, Position = new Vector3(-4115.024f, 95.615f, 4381.941f), YawDegrees = 315f },
            new() { Kind = StructurePieceKind.StairFiller, Prefab = filler, Position = new Vector3(-4113.610f, 95.615f, 4383.355f), YawDegrees = 315f },
            new() { Kind = StructurePieceKind.StairFiller, Prefab = filler, Position = new Vector3(-4113.504f, 95.615f, 4383.198f), YawDegrees = 337.5f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = stair, Position = new Vector3(-4112.931f, 96.115f, 4381.812f), YawDegrees = 337.5f },
            new() { Kind = StructurePieceKind.StairStep, Prefab = stair, Position = new Vector3(-4114.778f, 96.115f, 4381.046f), YawDegrees = 337.5f },
        };
        Func<int, int, float> ground = (x, z) => 88f;
        List<StructurePiece> laid = StairRailing.Lay(kit, walking, Array.Empty<StairEnd>(), ground, width: StairWidth.TwoStairsMetres);
        // The wedge corner sits near (-4112.693, 4383.852) between p (-4113.257, 4384.416) and q (-4112.389, 4383.118).
        var wedge = new Vector2(-4112.693f, 4383.852f);
        if (parapet)
        {
            Assert.Contains(laid, p => p.Kind == StructurePieceKind.Beam
                && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), wedge) < 0.9f
                && p.Position.y >= 96.0f);
        }
        else
        {
            Assert.Contains(laid, p => p.Kind == StructurePieceKind.Post
                && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), wedge) < 0.15f);
            Assert.True(laid.Count(p => p.Kind == StructurePieceKind.Beam
                && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), wedge) < 0.7f) >= 2,
                "expected rails closing both sides of the filler wedge corner");
        }
        var run = new StairRun { From = new Vector2(-4114f, 4387f), To = new Vector2(-4114f, 4381f), Width = StairWidth.TwoStairsMetres, Kit = kit };
        run.Pieces.AddRange(walking);
        Assert.Empty(StairGalleryTests.InTheWalk(run, laid));
    }
}
