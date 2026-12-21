using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// A valley crossed twice side by side (on a generated world; the case and its sources are
/// in Fixtures/besideviaduct.txt): the road "Crypt3 -> road" met the road from Mistlands_DvergrTownEntrance1 on the valley's
/// east side, rode it 45 m, left it, crossed the valley on a 40 m DvergrViaduct (4512, 5752) -> (4472, 5752) and ended on that
/// same road again on the west bank, where that road crosses the valley on the ground at its head, about 35 m north of the deck.
/// Its joins on the east bank were refused (held to a road over the grade cap), and the join's retries
/// (RoadNetworkGenerator.JoinTo) took it to a junction across the valley. The captured world (the save's road points in the
/// window, read by the save's own reader, RoadSpatialGrid.DeserializeAllRoadPoints; its laid record, RoadSpatialGrid.LoadLaid; the
/// world's 8 m samples as ApproachCaptureFile.World answers them) is the network the road met, without the road.
/// </summary>
[Collection("RoadStatics")]
public sealed class BesideViaductTests : IDisposable
{
    private const string Name = "besideviaduct.txt";
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _output;

    public BesideViaductTests(ITestOutputHelper output)
    {
        _output = output;
        Reset();
    }

    public void Dispose()
    {
        Reset();
        _scope.Dispose();
    }

    private static void Reset()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.ClearLaid();
        RoadTerrainModifier.ResetForWorld();
        PlacedLocations.Reset();
    }

    /// <summary>The capture: its window world, the saved road points ("net": the network the road met; "own": the road's;
    /// "later": the roads laid after it), the laid
    /// pieces by road, the ZoneLocation instances and the viaduct's banks as built.</summary>
    private sealed class Capture
    {
        public ApproachCaptureFile.World World = null!;
        public readonly List<(string kind, int cx, int cz, string[] f)> Points = new();
        public readonly List<(int road, int piece, string label, List<Vector2> points)> Laid = new();
        public readonly List<RoadLocationProtection.Footprint> Footprints = new();
        public Vector2 FromBank, ToBank;
        public float Deck;

        private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        public static Capture Load()
        {
            var c = new Capture { World = new ApproachCaptureFile.World(ApproachCaptureFile.Load(Name)) };
            foreach (string raw in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", Name)))
            {
                string[] f = raw.TrimEnd('\r').Split(',');
                switch (f[0])
                {
                    case "net": case "own": case "later":
                        c.Points.Add((f[0], int.Parse(f[1], CultureInfo.InvariantCulture), int.Parse(f[2], CultureInfo.InvariantCulture), f));
                        break;
                    case "laid":
                        c.Laid.Add((int.Parse(f[1], CultureInfo.InvariantCulture), int.Parse(f[2], CultureInfo.InvariantCulture), f[3],
                            f[4].Split('|').Select(p => p.Split(';')).Select(p => new Vector2(F(p[0]), F(p[1]))).ToList()));
                        break;
                    case "zonelocation": c.Footprints.Add(new RoadLocationProtection.Footprint(new Vector2(F(f[2]), F(f[3])), F(f[4]))); break;
                    case "viaduct": c.FromBank = new Vector2(F(f[1]), F(f[2])); c.ToBank = new Vector2(F(f[3]), F(f[4])); c.Deck = F(f[5]); break;
                }
            }
            return c;
        }

        /// <summary>The saved points of the kinds <paramref name="admit"/> takes, as a save holds them (RoadSpatialGrid.SerializeAllRoadPoints'
        /// format and encoding), in the save's cell order.</summary>
        public byte[] Network(Func<string, bool> admit)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms))
            {
                w.Write(RoadSpatialGrid.SavedFormat);
                w.Write(RoadSpatialGrid.SavedEncoding);
                var cells = Points.Where(p => admit(p.kind)).GroupBy(p => (p.cx, p.cz)).ToList();
                w.Write(cells.Count);
                foreach (var cell in cells)
                {
                    w.Write(cell.Key.cx); w.Write(cell.Key.cz);
                    var points = cell.ToList();
                    w.Write(points.Count);
                    foreach (var (_, _, _, f) in points)
                    {
                        w.Write(F(f[3])); w.Write(F(f[4])); w.Write(F(f[5])); w.Write(F(f[6]));
                        foreach (char flag in f[7]) w.Write(flag == '1');
                        if (f[7][2] == '1') { string[] l = f[8].Split(';'); w.Write(F(l[0])); w.Write(F(l[1])); }
                        w.Write(int.Parse(f[9], CultureInfo.InvariantCulture));
                    }
                }
                w.Write(0);
                w.Write((byte)0);
                w.Write(0f);
            }
            return ms.ToArray();
        }

        /// <summary>The laid record of the roads <paramref name="admit"/> takes (RoadSpatialGrid.SerializeLaid's format), each road's
        /// pieces in the window in travel order.</summary>
        public byte[] LaidRecord(Func<int, bool> admit)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms))
            {
                w.Write(4);
                var roads = Laid.Where(l => admit(l.road)).GroupBy(l => l.road).ToList();
                w.Write(roads.Count);
                foreach (var road in roads)
                {
                    w.Write(true); w.Write(road.First().label);
                    w.Write(false);
                    // Its committed length: none read (the network's own length is saved unknown, Network).
                    w.Write(0f);
                    // One turn, laid off any island (phase 0, island 0).
                    w.Write(0); w.Write(0);
                    w.Write(road.Count());
                    foreach (var piece in road)
                    {
                        w.Write(piece.points.Count);
                        foreach (Vector2 p in piece.points) { w.Write(p.x); w.Write(p.y); }
                    }
                }
            }
            return ms.ToArray();
        }

        /// <summary>The network the road met, loaded as a save is read: its road points ("net": none of road 225's, none of the
        /// roads laid after it), then its laid record.</summary>
        public void LoadNetworkItMet()
        {
            Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(Network(kind => kind == "net")), RoadSpatialGrid.LastReadRefusal);
            RoadSpatialGrid.LoadLaid(LaidRecord(road => road == MetRoad));
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        }
    }

    /// <summary>The road met (laid road 224, "Mistlands_DvergrTownEntrance1 -> road") and the road that crossed beside it
    /// (225, "Crypt3 -> road").</summary>
    private const int MetRoad = 224, CrossingRoad = 225;

    /// <summary>Where road 225 came up the valley's east side, 160 m before it met road 224 at (4573.4, 5736.9): its laid point
    /// 443 of piece 1.</summary>
    private static readonly Vector2 ArrivingFrom = new(4625.1f, 5619.5f);

    /// <summary>Where road 224's line crosses the viaduct's bisector (the valley's line under the deck's middle), and how far
    /// from the deck's middle: its ground crossing of the same valley.</summary>
    private static (Vector2 at, float offset) GroundCrossing(Capture c)
    {
        Vector2 mid = (c.FromBank + c.ToBank) * 0.5f, along = (c.ToBank - c.FromBank).normalized, across = new Vector2(-along.y, along.x);
        foreach (var piece in c.Laid.Where(l => l.road == MetRoad))
            for (int i = 1; i < piece.points.Count; i++)
            {
                float a = Vector2.Dot(piece.points[i - 1] - mid, along), b = Vector2.Dot(piece.points[i] - mid, along);
                if ((a > 0f) == (b > 0f)) continue;
                Vector2 at = Vector2.Lerp(piece.points[i - 1], piece.points[i], a / (a - b));
                return (at, Vector2.Dot(at - mid, across));
            }
        throw new InvalidOperationException("road 224 does not cross the viaduct's bisector in the window");
    }

    /// <summary>The captured case, as the save and the world have it: the road the viaduct's road met crosses the same valley
    /// on the ground beside the deck, 30 to 40 m from the deck's middle, within 3 m of the deck's height (82 m, its [VIADUCT]
    /// line), with the valley at least 8 m under the deck's middle; and the viaduct's road (225) begins and ends its own stretch
    /// on that road (224): it left the road it met and met it again across the valley.</summary>
    [Fact]
    public void TheRoadItMetCrossesTheSameValleyOnTheGroundBesideTheViaduct()
    {
        var c = Capture.Load();
        _scope.WithWorld(c.World).WithZdos().WithZoneSystem().WithScene();
        {
            c.LoadNetworkItMet();
            var (at, offset) = GroundCrossing(c);
            Assert.True(RoadSpatialGrid.TryGetRoadHeightWithin(at, 2f, out float road), "no road point at road 224's crossing");
            _output.WriteLine(FormattableString.Invariant($"deck {c.Deck:F2} m; road 224 crosses at ({at.x:F1}, {at.y:F1}), {offset:F1} m off the deck's middle, at {road:F2} m"));
            Assert.InRange(Mathf.Abs(offset), 30f, 40f);
            Assert.InRange(road - c.Deck, -3f, 3f);
            Vector2 mid = (c.FromBank + c.ToBank) * 0.5f;
            Assert.True(c.Deck - c.World.GetHeight(mid.x, mid.y) >= 8f);
            // Road 225's own stretch, from its piece 2 to its last piece: both its ends on road 224 as loaded.
            var own = c.Laid.Where(l => l.road == CrossingRoad && l.piece >= 2).OrderBy(l => l.piece).ToList();
            foreach (Vector2 end in new[] { own[0].points[0], own[own.Count - 1].points[own[own.Count - 1].points.Count - 1] })
                Assert.True(RoadSpatialGrid.TryGetRoadHeightWithin(end, 2f, out _), FormattableString.Invariant($"({end.x:F1}, {end.y:F1}) is not on road 224"));
        }
    }

    /// <summary>
    /// The rule: a join ends
    /// where it first meets the network, or is refused. "Meets" is the join search's own reach (RoadPathfinder.CellSize, the
    /// reach RoadNetworkRouting.JoinOnce passes FindPathToNetwork: a network point that near a cell is a junction there), so no
    /// point of the road built, before its last junction's end and a stretch beside a road (RoadNetworkGenerator.JunctionEnd +
    /// RoadBeside.MostRun, the owners BraidsNetwork judges a road's end by), lies within that reach of a road of the network it
    /// joins. No new threshold. The road comes up the valley's east side as road 225 did (from <see cref="ArrivingFrom"/>), the
    /// network as road 225 met it, joined as generation joins it (RoadNetworkGenerator.JoinTo, at the mod's defaults).
    /// On the captured 8 m ground (where the viaduct's own predicate refuses its banks) its joins on the east
    /// bank are refused as in game ("held to a road over the grade cap": road 224 there is on its own 31-35 % pitches; 42.1 %
    /// at (4592.6, 5723.8), 56.5 % at (4528.9, 5761.2); the game logged 42.2 % and 57.5 %), JoinOnce's retry excludes the
    /// junctions within JoinRetryApart of those, and its search runs on 7 m beside road 224 at (4576, 5728), then 21 m off it
    /// down the valley's east side and up its floor to road 224's own crossing at (4491.2, 5790.4): the valley's second road
    /// (in game: its 40 m viaduct, after riding road 224 45 m).
    /// JoinOnce asks the rule of
    /// every road it builds (RoadNetworkGenerator.PassesTheNetwork).
    /// </summary>
    [Fact]
    public void AJoinEndsWhereItMeetsTheNetworkOrIsRefused()
    {
        var c = Capture.Load();
        _scope.WithWorld(c.World).WithZdos().WithZoneSystem().WithScene();
        {
            RoadNetworkGenerator.MarkLocationsReady();
            RoadLocationProtection.Set(c.Footprints);
            c.LoadNetworkItMet();
            var finder = RoadNetworkGenerator.NewFinder(c.World, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), RoadRules.Default);
            var capture = new RoadNetworkGenerator.RoadCapture();
            bool joined;
            using (RoadNetworkGenerator.PlanningWith(finder, capture))
                joined = RoadNetworkGenerator.JoinTo(finder, ArrivingFrom, RoadNetworkGenerator.JoinTargets(_ => true), "Crypt3",
                    new Vector3(ArrivingFrom.x, 0f, ArrivingFrom.y), 0f, null, null, null, RoadRules.Default);
            if (!joined || capture.Road is not RoadNetworkGenerator.PlannedRoad built)
            {
                _output.WriteLine($"refused: {RoadSpatialGrid.LastRefusal}");
                return;
            }
            _output.WriteLine("path: " + string.Join(" ", built.Path.Select(p => FormattableString.Invariant($"({p.x:F0},{p.y:F0})"))));
            var points = built.Plans.SelectMany(plan => plan.Points).ToList();
            var heights = built.Plans.SelectMany(plan => plan.Heights).ToList();
            var along = new float[points.Count];
            for (int i = 1; i < points.Count; i++) along[i] = along[i - 1] + Vector2.Distance(points[i - 1], points[i]);
            float total = along[points.Count - 1], end = RoadNetworkGenerator.JunctionEnd + RoadBeside.MostRun;
            Vector2 last = points[points.Count - 1];
            _output.WriteLine(FormattableString.Invariant($"built to ({last.x:F1}, {last.y:F1}), {total:F0} m; crossings: {string.Join("; ", built.Crossings)}"));
            // Met as BraidsNetwork reads a road against the network (RoadNetworkGenerator.NetworkPlaces: on it, or beside it at its
            // height); where it comes within the join search's reach (RoadPathfinder.CellSize) is said for the record only.
            RoadBeside.Place[] place = RoadNetworkGenerator.NetworkPlaces(points, heights);
            for (int i = 0; i < points.Count; i++)
            {
                if (total - along[i] <= end) break;
                if (RoadSpatialGrid.TryGetRoadWithin(points[i], RoadPathfinder.CellSize, out Vector2 near))
                    _output.WriteLine(FormattableString.Invariant($"within the search's reach at ({points[i].x:F1}, {points[i].y:F1}), {Vector2.Distance(points[i], near):F1} m, {along[i]:F0} m along ({place[i]})"));
                if (place[i] == RoadBeside.Place.Off) continue;
                Assert.Fail(FormattableString.Invariant(
                    $"it meets the network ({place[i]}) at ({points[i].x:F1}, {points[i].y:F1}), {along[i]:F0} m along it, and runs on {total - along[i]:F0} m to ({last.x:F1}, {last.y:F1})"));
            }
        }
    }
}
