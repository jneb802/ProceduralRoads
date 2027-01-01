using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class FarLandsSurfaceTests
{
    /// <summary>A peer that knows its world's locations: none.</summary>
    private static readonly RoadLocationProtection.PaintGround NoLocations = new(new CellMap<RoadLocationProtection.Footprint[]>(), new Dictionary<(float, float), PlacedLocation>());

    private static Dictionary<Vector2i, RoadSpatialGrid.RoadPoint[]> CellsOf(IReadOnlyList<RoadSpatialGrid.RoadPoint> points)
    {
        var cells = new Dictionary<Vector2i, RoadSpatialGrid.RoadPoint[]>(RoadGridComparer.Instance);
        foreach (var home in points.GroupBy(p => RoadSpatialGrid.GetRoadGrid(p.p.x, p.p.y), RoadGridComparer.Instance)) cells[home.Key] = home.ToArray();
        return cells;
    }

    private static readonly CrossIslandReads.View NothingHidden = new(0, Array.Empty<int>());

    private static FarLandsSurface.Snapshot SnapshotOf(IReadOnlyList<RoadSpatialGrid.RoadPoint> points, HashSet<Vector2s>? excluded = null,
        RoadLocationProtection.PaintGround? ground = null, CrossIslandReads.View? view = null) =>
        FarLandsSurface.Build(CellsOf(points), view ?? NothingHidden, excluded, ground ?? NoLocations, previous: null);

    [Fact]
    public void PrintIsDeterministicAndOrderIndependent()
    {
        var a = new RoadSpatialGrid.RoadPoint(new Vector2(10f, 12f), 4f, 40f);
        var b = new RoadSpatialGrid.RoadPoint(new Vector2(14f, 12f), 4f, 41f);
        var c = new RoadSpatialGrid.RoadPoint(new Vector2(80f, 12f), 4f, 42f);

        var snap1 = SnapshotOf(new[] { a, b, c });
        var snap2 = SnapshotOf(new[] { c, a, b });

        uint p1 = FarLandsSurface.Print(snap1, -64f, -64f, 128f, 64f, 4f);
        uint p2 = FarLandsSurface.Print(snap2, -64f, -64f, 128f, 64f, 4f);

        Assert.NotEqual(0u, p1);
        Assert.Equal(p1, p2);

        // Moving one point inside the queried rectangle changes its print; unrelated rectangles stay unchanged.
        var bMoved = new RoadSpatialGrid.RoadPoint(new Vector2(14f, 13f), 4f, 41f);
        var snap3 = SnapshotOf(new[] { a, bMoved, c });
        Assert.NotEqual(p1, FarLandsSurface.Print(snap3, -32f, -32f, 32f, 32f, 4f));
        Assert.Equal(
            FarLandsSurface.Print(snap1, 64f, -32f, 128f, 32f, 4f),
            FarLandsSurface.Print(snap3, 64f, -32f, 128f, 32f, 4f));
    }

    [Fact]
    public void PrintAndPaintHandleBoundaryNonFiniteAndInvertedInputsSafely()
    {
        var snap = SnapshotOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f) });
        uint mask = 0x55112233u;

        // Forest queries ask spacing == 0: print is non-zero for walked roads, while paint leaves mask unchanged.
        Assert.NotEqual(0u, FarLandsSurface.Print(snap, -256f, -256f, 256f, 256f, 0f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, -256f, -256f, 256f, 256f, -1f));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 0f, 0f, 0f, mask, null));
        // Coarser than MaxPaintSpacing returns 0 / unchanged.
        Assert.Equal(0u, FarLandsSurface.Print(snap, -256f, -256f, 256f, 256f, 32f));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 0f, 0f, 32f, mask, null));
        // Non-finite inputs never throw.
        Assert.Equal(0u, FarLandsSurface.Print(snap, float.NaN, 0f, 10f, 10f, 4f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 0f, 0f, float.PositiveInfinity, 10f, 4f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 0f, 0f, 10f, 10f, float.NaN));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, float.NaN, 0f, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 0f, float.NegativeInfinity, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 0f, 0f, float.NaN, mask, null));
        // Extreme world coordinates beyond short zone limits never throw or wrap.
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 1e9f, -1e9f, 2f, mask, null));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 1e9f, 1e9f, 1.1e9f, 1.1e9f, 4f));
        // Inverted rectangle bounds match normal bounds.
        Assert.Equal(
            FarLandsSurface.Print(snap, -16f, -16f, 16f, 16f, 4f),
            FarLandsSurface.Print(snap, 16f, 16f, -16f, -16f, 4f));
        // Large world-spanning rectangle agrees with small zone rectangle.
        uint small = FarLandsSurface.Print(snap, -16f, -16f, 16f, 16f, 4f);
        uint huge = FarLandsSurface.Print(snap, -10000f, -10000f, 10000f, 10000f, 4f);
        Assert.NotEqual(0u, small);
        Assert.Equal(small, huge);
        // Null snapshot and distant roadless rectangle return 0.
        Assert.Equal(0u, FarLandsSurface.Print(null, -64f, -64f, 64f, 64f, 4f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 500f, 500f, 800f, 800f, 4f));
    }

    [Fact]
    public void PaintBlendsPavedPreservesAlphaLodFadesAndRespectsPlayerEdited()
    {
        var snap = SnapshotOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f) });
        uint baseMask = 0xAA102030u; // r=0x30, g=0x20, b=0x10, a=0xAA

        // Centerline at spacing 2 m -> full paved (r=0, g=0, b=255), alpha preserved.
        uint painted = FarLandsSurface.Paint(snap, 0f, 0f, 2f, baseMask, (_, _) => false);
        Assert.Equal(0xAAFF0000u, painted);

        // BlendPaved with 0.5 blend interpolates r/g toward 0, b toward 255, and keeps alpha exact.
        uint half = FarLandsSurface.BlendPaved(0xAA0064C8u, 0.5f); // r=200, g=100, b=0, a=0xAA
        Assert.Equal(0xAAu, (half >> 24) & 0xFFu);
        Assert.Equal(100u, half & 0xFFu);
        Assert.Equal(50u, (half >> 8) & 0xFFu);
        Assert.InRange((half >> 16) & 0xFFu, 127u, 128u);

        // LodFade curve: 1.0 up to 4 m, linear ramp to 0.25 at 16 m.
        Assert.Equal(1f, FarLandsSurface.LodFade(2f), 4);
        Assert.Equal(1f, FarLandsSurface.LodFade(4f), 4);
        Assert.Equal(0.75f, FarLandsSurface.LodFade(8f), 4);
        Assert.Equal(0.25f, FarLandsSurface.LodFade(16f), 4);

        // Spacing 16 m -> subtle partial blend (PaintMinLodFactor = 0.25), alpha preserved.
        uint coarse = FarLandsSurface.Paint(snap, 0f, 0f, 16f, 0xCC000000u, (_, _) => false);
        Assert.Equal(0xCCu, (coarse >> 24) & 0xFFu);
        Assert.InRange((coarse >> 16) & 0xFFu, 60u, 68u);

        // PlayerEdited must be asked on every call (never cached) and leave mask unchanged when true.
        bool edited = false;
        int calls = 0;
        Func<int, int, bool> check = (_, _) => { calls++; return edited; };
        Assert.Equal(0xAAFF0000u, FarLandsSurface.Paint(snap, 0f, 0f, 2f, baseMask, check));
        edited = true;
        Assert.Equal(baseMask, FarLandsSurface.Paint(snap, 0f, 0f, 2f, baseMask, check));
        Assert.Equal(2, calls);

        // Asked only where a road is near: not in a zone without one, nor in the road's own zone away from it.
        Assert.Equal(baseMask, FarLandsSurface.Paint(snap, 500f, 500f, 2f, baseMask, check));
        Assert.Equal(baseMask, FarLandsSurface.Paint(snap, 20f, 20f, 2f, baseMask, check));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void CrossBorderCaptureAtMaxSpacingHasNonZeroPrintWheneverPaintApplies()
    {
        // Point 3 m inside zone (0, 0) near border x=32 reaches into zone (1, 0) at spacing 16 m (capture 8 m + PaintEdge 1.7 m).
        var snap = SnapshotOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(29f, 0f), 4f, 40f) });
        uint baseMask = 0x10000000u;
        uint crossPainted = FarLandsSurface.Paint(snap, 36f, 0f, 16f, baseMask, null);
        Assert.NotEqual(baseMask, crossPainted);
        Assert.NotEqual(0u, FarLandsSurface.Print(snap, 34f, -10f, 90f, 10f, 16f));
    }

    [Fact]
    public void SkipsCutOnlyUnpaintedMoundHiddenIslandAndExcludedZonesAndFadesSeam()
    {
        var hiddenRoad = new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f) { island = 7 };
        var cut = new RoadSpatialGrid.RoadPoint(new Vector2(10f, 0f), 4f, 40f, cutOnly: true);
        var unpainted = new RoadSpatialGrid.RoadPoint(new Vector2(20f, 0f), 4f, 40f, unpainted: true);
        var mound = new RoadSpatialGrid.RoadPoint(new Vector2(30f, 0f), 4f, 40f, mound: true);
        var excludedPoint = new RoadSpatialGrid.RoadPoint(new Vector2(128f, 0f), 4f, 40f);
        // Zone (1, 0) covers x=32..96; border with excluded zone (2, 0) is at x=96.
        var nearSeam = new RoadSpatialGrid.RoadPoint(new Vector2(88f, 0f), 4f, 40f); // 8 m from excluded border -> seam weight 0.5
        var ford = new RoadSpatialGrid.RoadPoint(new Vector2(256f, 0f), 4f, 30f, paintOnly: true);

        var excluded = new HashSet<Vector2s> { new Vector2s(2, 0) };
        var view = new CrossIslandReads.View(0, new[] { 7 });
        var snap = SnapshotOf(new[] { hiddenRoad, cut, unpainted, mound, excludedPoint, nearSeam, ford }, excluded: excluded, view: view);
        var snapAdmitted = SnapshotOf(new[] { hiddenRoad, cut, unpainted, mound, excludedPoint, nearSeam, ford }, excluded: null, view: view);

        uint mask = 0x11000000u;
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 0f, 0f, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 10f, 0f, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 20f, 0f, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 30f, 0f, 2f, mask, null));
        Assert.Equal(mask, FarLandsSurface.Paint(snap, 128f, 0f, 2f, mask, null));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 100f, -20f, 150f, 20f, 4f));

        // Adjacent to excluded zone: paint fades smoothly (at 8 m from border -> 0.5 strength) and print differs when admitted.
        uint faded = FarLandsSurface.Paint(snap, 88f, 0f, 2f, mask, null);
        Assert.InRange((faded >> 16) & 0xFFu, 120u, 135u);
        Assert.Equal(0x11FF0000u, FarLandsSurface.Paint(snapAdmitted, 88f, 0f, 2f, mask, null));
        Assert.NotEqual(
            FarLandsSurface.Print(snap, 40f, -10f, 90f, 10f, 4f),
            FarLandsSurface.Print(snapAdmitted, 40f, -10f, 90f, 10f, 4f));
        Assert.Contains(new Vector2s(1, 0), FarLandsSurface.DiffZones(snap, snapAdmitted, 0f, 0f));

        // Paint-only waded ford IS painted.
        Assert.Equal(0x11FF0000u, FarLandsSurface.Paint(snap, 256f, 0f, 2f, mask, null));
    }

    /// <summary>One rule for the terrain writer and the distant view: what the writer may paint now, a captured ground allows, and
    /// still allows once the world has gone. A road into a location paints in that location's footprint alone, where no other's
    /// lies, and not under the location's own pieces.</summary>
    [Fact]
    public void TheCapturedPaintRuleIsTheWritersOwn()
    {
        Vector2 a = new(0f, 0f), b = new(12f, 0f), piece = new(-8f, 0f), none = RoadSpatialGrid.RoadPoint.NoLocation;
        RoadLocationProtection.Reset();
        PlacedLocations.Reset();
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(a, 15f), new RoadLocationProtection.Footprint(b, 15f) });
            PlacedLocations.Ready(LocationWithAPiece(a, piece, (_, _) => 40f));
            var cases = new (Vector2 at, bool into, Vector2 location, bool may)[]
            {
                (new(-40f, 0f), false, default, true), (new(-5f, 0f), false, default, false), (new(-5f, 0f), true, a, true),
                (new(-5f, 0f), true, b, false), (new(-5f, 0f), true, none, false), (new(6f, 0f), true, a, false), (piece, true, a, false),
            };
            RoadLocationProtection.PaintGround captured = RoadLocationProtection.CapturePaintGround()!;
            Assert.True(captured.Known);
            foreach (var (at, into, location, may) in cases)
            {
                Assert.Equal(may, RoadLocationProtection.MayPaint(at, into, location));
                Assert.Equal(may, captured.Allows(at, into, location));
            }
            FarLandsSurface.Snapshot road = SnapshotOf(new[]
            {
                new RoadSpatialGrid.RoadPoint(new Vector2(-5f, 0f), 4f, 40f, intoLocation: true, location: a),
                new RoadSpatialGrid.RoadPoint(piece, 4f, 40f, intoLocation: true, location: a),
            }, ground: captured);
            Assert.Equal(0x00FF0000u, FarLandsSurface.Paint(road, -5f, 0f, 2f, 0u, null));
            Assert.Equal(0u, FarLandsSurface.Paint(road, piece.x, piece.y, 2f, 0u, null));

            RoadLocationProtection.Reset();
            PlacedLocations.Reset();
            foreach (var (at, into, location, may) in cases) Assert.Equal(may, captured.Allows(at, into, location));
        }
        finally { RoadLocationProtection.Reset(); PlacedLocations.Reset(); }
    }

    /// <summary>A peer that cannot know the locations (a joined player) draws the road everywhere, under a print of its own; the
    /// terrain writer paints nothing there.</summary>
    [Fact]
    public void WithoutTheLocationsTheRoadIsDrawnEverywhereUnderAnotherPrint()
    {
        var source = RoadLocationProtection.Source;
        RoadLocationProtection.Reset();
        RoadLocationProtection.Source = () => null;
        try
        {
            RoadLocationProtection.PaintGround unknown = RoadLocationProtection.CapturePaintGround()!;
            Assert.False(unknown.Known);
            Assert.False(RoadLocationProtection.MayPaint(default, false, default));
            var points = new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f) };
            FarLandsSurface.Snapshot joined = SnapshotOf(points, ground: unknown), host = SnapshotOf(points);
            Assert.Equal(0x00FF0000u, FarLandsSurface.Paint(joined, 0f, 0f, 2f, 0u, null));
            Assert.NotEqual(FarLandsSurface.Print(host, -8f, -8f, 8f, 8f, 2f), FarLandsSurface.Print(joined, -8f, -8f, 8f, 8f, 2f));
        }
        finally { RoadLocationProtection.Source = source; RoadLocationProtection.Reset(); }
    }

    /// <summary>A new snapshot reads again only the cells whose points changed; one that held an island still hidden is read again
    /// though its points are the same.</summary>
    [Fact]
    public void OnlyChangedCellsAreReadAgain()
    {
        var cells = CellsOf(new[]
        {
            new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f), new RoadSpatialGrid.RoadPoint(new Vector2(640f, 0f), 4f, 40f),
            new RoadSpatialGrid.RoadPoint(new Vector2(1280f, 0f), 4f, 40f) { island = 7 },
        });
        FarLandsSurface.Snapshot first = FarLandsSurface.Build(cells, new CrossIslandReads.View(0, new[] { 7 }), null, NoLocations, null);
        cells[new Vector2i(10, 0)] = new[] { new RoadSpatialGrid.RoadPoint(new Vector2(641f, 0f), 4f, 40f) };
        FarLandsSurface.Snapshot next = FarLandsSurface.Build(cells, NothingHidden, null, NoLocations, first);

        Assert.Same(first.Cells[new Vector2i(0, 0)], next.Cells[new Vector2i(0, 0)]);
        Assert.NotSame(first.Cells[new Vector2i(10, 0)], next.Cells[new Vector2i(10, 0)]);
        Assert.NotSame(first.Cells[new Vector2i(20, 0)], next.Cells[new Vector2i(20, 0)]);
        Assert.Equal(new[] { new Vector2s(10, 0), new Vector2s(20, 0) }, FarLandsSurface.DiffZones(first, next, 0f, 0f));
        // The same as one made with nothing to take from.
        FarLandsSurface.Snapshot whole = FarLandsSurface.Build(cells, NothingHidden, null, NoLocations, null);
        Assert.Empty(FarLandsSurface.DiffZones(whole, next, 0f, 0f));
        Assert.Equal(0x00FF0000u, FarLandsSurface.Paint(next, 1280f, 0f, 2f, 0u, null));
    }

    /// <summary>A zone's print holds the footprints its paint can meet: another radius or place gives another print, though the points
    /// are the same and a snapshot was there before; one out of the paint's reach changes nothing.</summary>
    [Fact]
    public void AFootprintOverThePaintIsInThePrint()
    {
        RoadLocationProtection.PaintGround With(params (float x, float radius)[] footprints)
        {
            RoadLocationProtection.Reset();
            RoadLocationProtection.Set(footprints.Select(f => new RoadLocationProtection.Footprint(new Vector2(f.x, 0f), f.radius)));
            return RoadLocationProtection.CapturePaintGround()!;
        }
        try
        {
            var cells = CellsOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f) });
            FarLandsSurface.Snapshot first = FarLandsSurface.Build(cells, NothingHidden, null, With((30f, 25f)), null);
            uint Print(RoadLocationProtection.PaintGround ground) =>
                FarLandsSurface.Print(FarLandsSurface.Build(cells, NothingHidden, null, ground, first), -8f, -8f, 8f, 8f, 2f);
            uint print = FarLandsSurface.Print(first, -8f, -8f, 8f, 8f, 2f);
            Assert.Equal(print, Print(With((30f, 25f))));
            Assert.Equal(print, Print(With((200f, 50f), (30f, 25f))));
            Assert.NotEqual(print, Print(With((30f, 26f))));
            Assert.NotEqual(print, Print(With((31f, 25f))));
            Assert.NotEqual(print, Print(With((30f, 25f), (-20f, 15f))));
            Assert.NotEqual(print, Print(With((200f, 50f))));
        }
        finally { RoadLocationProtection.Reset(); }
    }

    /// <summary>A Location's body is measured as the snapshot is made: no paint reads the ground round it.</summary>
    [Fact]
    public void NoPaintReadsTheGround()
    {
        Vector2 a = new(0f, 0f), piece = new(-8f, 0f);
        RoadLocationProtection.Reset();
        PlacedLocations.Reset();
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(a, 15f) });
            int reads = 0;
            Func<float, float, float> ground = (_, _) => { reads++; return 40f; };
            PlacedLocations.Ready(LocationWithAPiece(a, piece, ground));
            FarLandsSurface.Snapshot road = SnapshotOf(new[] { new RoadSpatialGrid.RoadPoint(piece, 4f, 40f, intoLocation: true, location: a) },
                ground: RoadLocationProtection.CapturePaintGround());
            Assert.True(reads > 0);
            reads = 0;
            Assert.Equal(0u, FarLandsSurface.Paint(road, piece.x, piece.y, 2f, 0u, null));
            Assert.Equal(0, reads);

            // The Location made ready again, another object: measured as the next snapshot is made, though its cell is kept.
            PlacedLocations.Ready(LocationWithAPiece(a, piece, ground));
            reads = 0;
            var cells = road.Cells.ToDictionary(c => c.Key, c => c.Value.Points);
            FarLandsSurface.Snapshot next = FarLandsSurface.Build(cells, NothingHidden, null, RoadLocationProtection.CapturePaintGround()!, road);
            Vector2i home = RoadSpatialGrid.GetRoadGrid(piece.x, piece.y);
            Assert.Same(road.Cells[home], next.Cells[home]);
            Assert.True(reads > 0);
            reads = 0;
            Assert.Equal(0u, FarLandsSurface.Paint(next, piece.x, piece.y, 2f, 0u, null));
            Assert.Equal(0, reads);
        }
        finally { RoadLocationProtection.Reset(); PlacedLocations.Reset(); }
    }

    internal static PlacedLocation LocationWithAPiece(Vector2 centre, Vector2 piece, Func<float, float, float> ground) => new()
    {
        Record = new PlacedLocationRecord { Centre = centre, Prefab = "Mistlands_GuardTower1_ruined_new" }, Ground = ground,
        Shape = PlacedLocationShape.Of(centre, 0f, PlacedLocationShape.DoorFlat, 0f,
            new[] { new LocationRock(piece, 0.25f, 0.25f, 0f, 40f, 42f, "dvergrprops_wood_wall", built: true) }, ground, false, 40f,
            "Mistlands_GuardTower1_ruined_new", bodyKnown: true),
    };

    /// <summary>What a tile being built reads stays as it was: a hidden island laid in the same cell, the network's points tagged as
    /// a kept network's in place (the grid's arrays themselves, no copy), and the grid cleared.</summary>
    [Fact]
    public void ASnapshotReadsTheSameWhateverTheGridDoesNext()
    {
        RoadSpatialGrid.Clear();
        CrossIslandReads.EndStaging();
        try
        {
            var world = new FlatWorld();
            Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0f, 0f), new(8f, 0f) }, 4f, world, RoadRules.Plain));
            RoadSpatialGrid.FinalizeRoadNetwork();
            FarLandsSurface.Snapshot snap = FarLandsSurface.Capture()!.Build(null);
            uint print = FarLandsSurface.Print(snap, -32f, -32f, 32f, 32f, 4f);
            RoadSpatialGrid.RoadPoint[] stored = RoadSpatialGrid.CellPoints(new Vector2i(0, 0))!;
            Assert.Same(stored, snap.Cells[new Vector2i(0, 0)].Points);

            RoadSpatialGrid.ForgetOn(RoadSpatialGrid.Going.Nothing, tag: CrossIslandReads.Kept);
            Assert.Same(stored, RoadSpatialGrid.CellPoints(new Vector2i(0, 0)));
            Assert.All(stored, p => Assert.Equal(CrossIslandReads.Kept, p.island));
            CrossIslandReads.Hide(42);
            CrossIslandReads.On(42, () =>
            {
                RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0f, 20f), new(8f, 20f) }, 4f, world, RoadRules.Plain);
                return 0;
            });
            FarLandsSurface.Snapshot staged = FarLandsSurface.Capture()!.Build(snap);
            RoadSpatialGrid.Clear();
            foreach (FarLandsSurface.Snapshot held in new[] { snap, staged })
            {
                Assert.Equal(0x22FF0000u, FarLandsSurface.Paint(held, 4f, 0f, 2f, 0x22000000u, null));
                Assert.Equal(0x22000000u, FarLandsSurface.Paint(held, 4f, 20f, 2f, 0x22000000u, null));
                Assert.Equal(print, FarLandsSurface.Print(held, -32f, -32f, 32f, 32f, 4f));
            }
        }
        finally
        {
            CrossIslandReads.EndStaging();
            RoadSpatialGrid.Clear();
        }
    }

    [Fact]
    public void DiffZonesMergeAndDrainPreserveUnsentTailAndOrderNearestFirst()
    {
        var oldSnap = SnapshotOf(new[]
        {
            new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f),     // zone (0, 0) - unchanged
            new RoadSpatialGrid.RoadPoint(new Vector2(640f, 0f), 4f, 40f),   // zone (10, 0) - removed
        });
        var newSnap = SnapshotOf(new[]
        {
            new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f),     // zone (0, 0) - unchanged
            new RoadSpatialGrid.RoadPoint(new Vector2(128f, 0f), 4f, 40f),   // zone (2, 0) - added (nearer)
            new RoadSpatialGrid.RoadPoint(new Vector2(-320f, 0f), 4f, 40f),  // zone (-5, 0) - added (middle)
        });

        List<Vector2s> diff = FarLandsSurface.DiffZones(oldSnap, newSnap, 100f, 0f);
        Assert.Equal(new[] { new Vector2s(2, 0), new Vector2s(-5, 0), new Vector2s(10, 0) }, diff);

        // Drain first 1, then merge a second batch overlapping (-5, 0) and adding (1, 0): unsent (10, 0) must not be dropped.
        var sent = new List<(int x, int z)>();
        int cursor = 0;
        Assert.Equal(1, FarLandsSurface.DrainZoneChanges(diff, ref cursor, (x, z) => sent.Add((x, z)), limit: 1));
        Assert.Equal(new[] { (2, 0) }, sent);

        var incoming = new List<Vector2s> { new(-5, 0), new(1, 0) };
        List<Vector2s> merged = FarLandsSurface.MergeZoneChanges(diff, cursor, incoming, 100f, 0f);
        Assert.Equal(new[] { new Vector2s(1, 0), new Vector2s(-5, 0), new Vector2s(10, 0) }, merged);

        cursor = 0;
        Assert.Equal(3, FarLandsSurface.DrainZoneChanges(merged, ref cursor, (x, z) => sent.Add((x, z)), limit: 256));
        Assert.Empty(merged);
        Assert.Equal(0, cursor);
        Assert.Equal(new[] { (2, 0), (1, 0), (-5, 0), (10, 0) }, sent);
    }

    [Fact]
    public void NetworkCutoffExcludeStagedRaisesExcludedChangedOnlyWhenAddingZones()
    {
        using var scope = new ValheimWorldScope().WithZoneSystem();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        int notifications = 0;
        Action handler = () => notifications++;
        NetworkCutoff.ExcludedChanged += handler;
        try
        {
            NetworkCutoff.ExcludeStaged(new[] { new Vector2s(3, 4) });
            Assert.Equal(1, notifications);
            // Excluding the same zone again is a no-op.
            NetworkCutoff.ExcludeStaged(new[] { new Vector2s(3, 4) });
            Assert.Equal(1, notifications);
            // The copy holds the added zone.
            HashSet<Vector2s>? snap = NetworkCutoff.ExcludedNow();
            Assert.NotNull(snap);
            Assert.Contains(new Vector2s(3, 4), snap!);
        }
        finally
        {
            NetworkCutoff.ExcludedChanged -= handler;
            NetworkCutoff.Forget();
        }
    }

    [Fact]
    public void ClearedAndForestPrintCoverRoadsAndPlannedStructures()
    {
        var roadPts = new[]
        {
            new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 40f),
            new RoadSpatialGrid.RoadPoint(new Vector2(64f, 0f), 4f, 38f, cutOnly: true),
            new RoadSpatialGrid.RoadPoint(new Vector2(128f, 0f), 4f, 42f, mound: true),
        };
        var walk = new StairSupport.Walk(new Vector2(190f, 0f), 90f, 6f, 4f, 43f, stair: false, thickness: 0.2f);
        var clearByZone = new Dictionary<Vector2s, (List<StairSupport.Walk>, List<(Vector3, float)>)>
        {
            [new Vector2s(3, 0)] = (new List<StairSupport.Walk> { walk }, new List<(Vector3, float)> { (new Vector3(200f, 45f, 10f), 3f) }),
        };
        var structureClear = FarLandsSurface.BuildStructureClearing(clearByZone);
        var snap = FarLandsSurface.Build(CellsOf(roadPts), NothingHidden, null, NoLocations, null,
            structureClear: structureClear);

        // Walked road clears within w * VegetationClearMultiplier; outside stays uncleared.
        Assert.True(FarLandsSurface.Cleared(snap, 0f, 0f));
        Assert.True(FarLandsSurface.Cleared(snap, 1.5f, 1.5f));
        Assert.False(FarLandsSurface.Cleared(snap, 4f, 0f));
        Assert.NotEqual(0u, FarLandsSurface.Print(snap, -16f, -16f, 16f, 16f, 0f));

        // Cut-only and mound points do NOT clear forest and have 0 forest print.
        Assert.False(FarLandsSurface.Cleared(snap, 64f, 0f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 48f, -16f, 80f, 16f, 0f));
        Assert.False(FarLandsSurface.Cleared(snap, 128f, 0f));
        Assert.Equal(0u, FarLandsSurface.Print(snap, 112f, -16f, 144f, 16f, 0f));

        // Planned bridge/staircase walks and clear areas clear forest and return non-zero print at spacing 0.
        Assert.True(FarLandsSurface.Cleared(snap, 193f, 0f));
        Assert.True(FarLandsSurface.Cleared(snap, 202f, 12f));
        Assert.False(FarLandsSurface.Cleared(snap, 193f, 5f));
        Assert.NotEqual(0u, FarLandsSurface.Print(snap, 180f, -16f, 210f, 20f, 0f));
        // Structure-only zone has no road terrain print at spacing > 0.
        Assert.Equal(0u, FarLandsSurface.Print(snap, 180f, -16f, 210f, 20f, 4f));
    }

    [Fact]
    public void DeltaLevelsRoadsCutsStairsRespectsPlayerEditedAndClamps()
    {
        var world = new FlatWorld(); // constant 40 m natural ground
        var pts = new[]
        {
            // Raised road at x=0 (target 43 m => +3 m delta)
            new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 43f),
            // Deeply lowered cut-only point at x=64 (target 36 m => -4 m delta)
            new RoadSpatialGrid.RoadPoint(new Vector2(64f, 0f), 4f, 36f, cutOnly: true),
            // Cut-only point ABOVE ground at x=128 (target 45 m => 0 delta, cuts never raise)
            new RoadSpatialGrid.RoadPoint(new Vector2(128f, 0f), 4f, 45f, cutOnly: true),
            // Extreme road height at x=192 (target 60 m => clamped to +TerrainDeltaMax)
            new RoadSpatialGrid.RoadPoint(new Vector2(192f, 0f), 4f, 60f),
        };
        var snap = FarLandsSurface.Build(CellsOf(pts), NothingHidden, null, NoLocations, null, world: world);

        // Flat core road levelling at spacing <= 4 m gives exact +3 m.
        Assert.Equal(3f, FarLandsSurface.Delta(snap, 0f, 0f, 2f, null), 2);
        // Coarse LOD spacing fades delta smoothly.
        Assert.Equal(3f * FarLandsSurface.LodFade(16f), FarLandsSurface.Delta(snap, 0f, 0f, 16f, null), 2);
        // Coarser than MaxDeltaSpacing or spacing <= 0 returns 0.
        Assert.Equal(0f, FarLandsSurface.Delta(snap, 0f, 0f, 32f, null));
        Assert.Equal(0f, FarLandsSurface.Delta(snap, 0f, 0f, 0f, null));

        // PlayerEdited zone returns 0 so saved edits are never doubled.
        Assert.Equal(0f, FarLandsSurface.Delta(snap, 0f, 0f, 2f, (zx, zz) => zx == 0 && zz == 0));

        // Staircase cut lowers ground to 36 m (-4 m), and cut above ground changes nothing.
        Assert.Equal(-4f, FarLandsSurface.Delta(snap, 64f, 0f, 2f, null), 2);
        Assert.Equal(0f, FarLandsSurface.Delta(snap, 128f, 0f, 2f, null));

        // Clamped to TerrainDeltaMax.
        Assert.Equal(RoadConstants.TerrainDeltaMax, FarLandsSurface.Delta(snap, 192f, 0f, 2f, null), 2);

        // Changing road height changes the zone's terrain print.
        var ptsMoved = new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 44f) };
        var snapMoved = FarLandsSurface.Build(CellsOf(ptsMoved), NothingHidden, null, NoLocations, null, world: world);
        Assert.NotEqual(
            FarLandsSurface.Print(snap, -16f, -16f, 16f, 16f, 4f),
            FarLandsSurface.Print(snapMoved, -16f, -16f, 16f, 16f, 4f));
    }

    [Fact]
    public void BuildZonePiecesPacksPrefabsRotationsScalesAndFiltersMalformed()
    {
        var unscaledZone = new Vector2s(1, 2);
        var scaledZone = new Vector2s(3, 4);
        var byZone = new Dictionary<Vector2s, List<StructurePiece>>
        {
            [unscaledZone] = new List<StructurePiece>
            {
                new StructurePiece { Prefab = "wood_floor", Position = new Vector3(64f, 35f, 128f), YawDegrees = 90f },
                new StructurePiece { Prefab = "wood_beam", Position = new Vector3(float.NaN, 35f, 128f) }, // filtered out
            },
            [scaledZone] = new List<StructurePiece>
            {
                new StructurePiece { Prefab = "blackmarble_2x2x2", Position = new Vector3(192f, 40f, 256f) },
                new StructurePiece { Prefab = BuriedPieces.PierRockPrefab, Position = new Vector3(192f, 32f, 256f), Scale = 1.75f },
            },
        };

        var built = FarLandsSurface.BuildZonePieces(byZone);
        Assert.Equal(2, built.Count);

        FarLandsSurface.ZonePieces z1 = built[unscaledZone];
        Assert.Single(z1.Prefabs);
        Assert.Equal("wood_floor".GetStableHashCode(), z1.Prefabs[0]);
        Assert.Null(z1.Scales);
        Assert.NotEqual(0u, z1.Print);

        FarLandsSurface.ZonePieces z2 = built[scaledZone];
        Assert.Equal(2, z2.Prefabs.Length);
        Assert.NotNull(z2.Scales);
        Assert.Equal(1f, z2.Scales![0]);
        Assert.Equal(1.75f, z2.Scales![1]);

        // Rebuilding unchanged zones with previous reuses the same ZonePieces instances.
        var rebuilt = FarLandsSurface.BuildZonePieces(byZone, built);
        Assert.Same(z1, rebuilt[unscaledZone]);
        Assert.Same(z2, rebuilt[scaledZone]);
    }

    [Fact]
    public void DeltaDeduplicatesBorderPointsUsesWalkFloorSnapshotAndUnmemoizedGround()
    {
        var world = new FlatWorld(); // constant 40 m natural ground
        // Place two road points straddling the 64 m grid cell border at x = 32:
        // pA in cell (0, 0) duplicated into cell (1, 0) as RoadSpatialGrid does near cell edges;
        // pB in cell (1, 0) only. Without home==(gx,gy) dedup, pA would be double-weighted.
        var pA = new RoadSpatialGrid.RoadPoint(new Vector2(31.5f, 0f), 4f, 44f);
        var pB = new RoadSpatialGrid.RoadPoint(new Vector2(32.5f, 0f), 4f, 40f);
        var cells = new Dictionary<Vector2i, RoadSpatialGrid.RoadPoint[]>(RoadGridComparer.Instance)
        {
            [new Vector2i(0, 0)] = new[] { pA },
            [new Vector2i(1, 0)] = new[] { pA, pB },
        };
        var snap = FarLandsSurface.Build(cells, NothingHidden, null, NoLocations, null, world: world);
        // At x = 32.0 (equidistant from pA=44 and pB=40), exact average is 42.0 (+2 m delta), not 42.67 (+2.67 m).
        Assert.Equal(2f, FarLandsSurface.Delta(snap, 32f, 0f, 2f, null), 2);

        // WalkFloor snapshot clamps staircase cuts independently of live StairStructures state and changes Zone.Print.
        var cutPt = new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 34f, cutOnly: true);
        var cutCells = CellsOf(new[] { cutPt });
        var cutNoFloor = FarLandsSurface.Build(cutCells, NothingHidden, null, NoLocations, null, world: world);
        var walkFloors = new Dictionary<(int, int), float> { [(0, 0)] = 38f };
        var cutWithFloor = FarLandsSurface.Build(cutCells, NothingHidden, null, NoLocations, null, world: world, walkFloors: walkFloors);
        Assert.Equal(-6f, FarLandsSurface.Delta(cutNoFloor, 0f, 0f, 2f, null), 2);
        Assert.Equal(-2f, FarLandsSurface.Delta(cutWithFloor, 0f, 0f, 2f, null), 2);
        Assert.NotEqual(
            FarLandsSurface.Print(cutNoFloor, -16f, -16f, 16f, 16f, 4f),
            FarLandsSurface.Print(cutWithFloor, -16f, -16f, 16f, 16f, 4f));

        // RoadRules change invalidates Zone.Print even when points are identical.
        var rulesA = RoadRules.Default;
        var rulesB = rulesA with { FlatCoreRatio = rulesA.FlatCoreRatio * 0.5f };
        var snapA = FarLandsSurface.Build(CellsOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 43f) }), NothingHidden, null, NoLocations, null, world: world, rules: rulesA);
        var snapB = FarLandsSurface.Build(CellsOf(new[] { new RoadSpatialGrid.RoadPoint(new Vector2(0f, 0f), 4f, 43f) }), NothingHidden, null, NoLocations, snapA, world: world, rules: rulesB);
        Assert.NotEqual(
            FarLandsSurface.Print(snapA, -16f, -16f, 16f, 16f, 4f),
            FarLandsSurface.Print(snapB, -16f, -16f, 16f, 16f, 4f));

        // Calling Delta on an external thread while HeightsWindow is open does not allocate a thread-local Heights cache.
        var window = BiomeBlendedHeight.BeginHeights(world);
        try
        {
            RoadNetworkGenerator.GenerationScratch? leaked = null;
            var t = new System.Threading.Thread(() =>
            {
                _ = FarLandsSurface.Delta(snapA, 0f, 0f, 2f, null);
                leaked = BiomeBlendedHeight.WorkerCacheForTests;
            });
            t.Start();
            t.Join();
            Assert.Null(leaked);
        }
        finally { BiomeBlendedHeight.EndHeights(window); }
    }

    [Fact]
    public void BuildFiltersExcludedZonesOutOfZonePieces()
    {
        var excluded = new HashSet<Vector2s> { new Vector2s(1, 2) };
        var pieces = FarLandsSurface.BuildZonePieces(new Dictionary<Vector2s, List<StructurePiece>>
        {
            [new Vector2s(1, 2)] = new() { new StructurePiece { Prefab = "wood_floor", Position = new Vector3(64f, 35f, 128f) } },
            [new Vector2s(3, 4)] = new() { new StructurePiece { Prefab = "wood_floor", Position = new Vector3(192f, 35f, 256f) } },
        });
        var snap = FarLandsSurface.Build(Array.Empty<KeyValuePair<Vector2i, RoadSpatialGrid.RoadPoint[]>>(),
            NothingHidden, excluded, NoLocations, null, pieces: pieces);
        Assert.False(snap.Pieces.ContainsKey(new Vector2s(1, 2)));
        Assert.True(snap.Pieces.ContainsKey(new Vector2s(3, 4)));
    }

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
    }
}
