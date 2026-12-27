using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A tooling probe of what the distant view costs, not a suite test: it does nothing unless ROADS_FARLANDS_PROBE names an output
/// file. Then it lays about 150,000 road points over a whole world with 8,000 Locations' footprints and writes the time of each
/// part of a network change (FarLandsSurface.Capture, on the main thread; Facts.Build and DiffZones, on the worker), and of
/// measuring the body of each captured Location (Fixtures/approach-capture-*).
/// </summary>
public sealed class FarLandsProbeTests
{
    [Fact]
    public void ReadProbe()
    {
        string? output = Environment.GetEnvironmentVariable("ROADS_FARLANDS_PROBE");
        if (string.IsNullOrEmpty(output)) return;
        var report = new StringBuilder();
        double Best(string what, int rounds, Action run)
        {
            double first = 0, best = double.MaxValue;
            for (int i = 0; i < rounds; i++)
            {
                long at = Stopwatch.GetTimestamp();
                run();
                double ms = (Stopwatch.GetTimestamp() - at) * 1000.0 / Stopwatch.Frequency;
                if (i == 0) first = ms;
                best = Math.Min(best, ms);
            }
            report.AppendLine(FormattableString.Invariant($"{what}: first {first:F2} ms, best of {rounds} {best:F2} ms"));
            return best;
        }

        RoadSpatialGrid.Clear();
        RoadLocationProtection.Reset();
        try
        {
            RoadLocationProtection.Set(Enumerable.Range(0, 8000).Select(i =>
                new RoadLocationProtection.Footprint(new Vector2(i % 90 * 220f - 9900f, i / 90 * 220f - 9900f), 20f)));
            for (int road = 0; road < 150; road++)
            {
                float x0 = road % 10 * 1900f - 9000f, z0 = road / 10 * 1200f - 9000f;
                var line = Enumerable.Range(0, 1000).Select(i => new Vector2(x0 + i, z0 + 60f * Mathf.Sin(i / 90f))).ToList();
                RoadSpatialGrid.CommitLevelled(line, line.ConvertAll(_ => 40f), RoadConstants.RoadWidth);
            }
            FarLandsSurface.Facts facts = null!;
            FarLandsSurface.Snapshot shown = null!, next = null!;
            Best("capture (main thread)", 10, () => facts = FarLandsSurface.Capture()!);
            Best("snapshot, every cell read (worker)", 10, () => shown = facts.Build(null));
            RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0f, 9500f), new(1f, 9500f) }, new List<float> { 40f, 40f }, RoadConstants.RoadWidth);
            facts = FarLandsSurface.Capture()!;
            Best("snapshot, one road added (worker)", 10, () => next = facts.Build(shown));
            List<Vector2s> changed = null!;
            Best("changed zones (worker)", 10, () => changed = FarLandsSurface.DiffZones(shown, next, 0f, 0f));
            Assert.InRange(shown.Cells.Values.Sum(c => c.Points.Length), 150000, 400000);
            Assert.InRange(changed.Count, 1, 4);
            report.AppendLine($"cells {shown.Cells.Count}, zones {shown.Zones.Count}, stored records {shown.Cells.Values.Sum(c => c.Points.Length)}");
        }
        finally { RoadSpatialGrid.Clear(); RoadLocationProtection.Reset(); }

        foreach (string name in new[] { "approach-capture-mountaincave.txt", "approach-capture-tower-corner.txt", "approach-capture-tower-crest.txt" })
        {
            using var scope = new Valheim.Testing.Doubles.ValheimWorldScope();
            ApproachCaptureFile capture = ApproachCaptureFile.Load(name);
            var world = new ApproachCaptureFile.World(capture);
            scope.WithWorld(world);
            PlacedLocation location = capture.Prepare(world);
            Best($"body of {name} ({location.Shape.Body.Count()} pieces and boulders, {location.Shape.Rocks.Count()} rocks)", 2,
                () => RoadNetworkGenerator.UnderLocationBody(location, location.Centre));
            RoadNetworkGenerator.Reset();
            PlacedLocations.Reset();
            RoadLocationProtection.Reset();
        }
        File.WriteAllText(output, report.ToString());
    }
}
