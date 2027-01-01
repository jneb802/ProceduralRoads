using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Every value a biome changes, read for every biome through the code that answers it, against the approved table
/// (<see cref="BiomeRulesSnapshot.Expected"/>). The table is data only and changes only with an approved rule: moving where
/// a value is defined (docs/OWNERS.md, the rule values and their biome overrides) leaves it as it is. The readers below are
/// the code's own entry points; a move changes a reader's name here, never an expected line.
/// Each biome is read on a world wholly in that biome: the search's step prices on hills (the stair price, the meander, the
/// steep ground; no route hashed: the table holds rule values only, routes are pinned by the world runs), a river crossed at three depths (fords, wades and a swamp bridge's banks; the crossing the search takes), the water lines, the locations, the kits, the
/// rocks, the earthwork faces and the ridges.
/// </summary>
[Collection("RoadStatics")]
public sealed class BiomeRulesSnapshotTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly ValheimWorldScope _scope = new();
    public BiomeRulesSnapshotTests(ITestOutputHelper output) { _out = output; }
    public void Dispose() => _scope.Dispose();

    /// <summary>Gentle hills (the meander's ground: every slope under RoadPathfinder.MeanderFlat), or with
    /// <see cref="Ramp"/> a climb of 0.42 from x = -60 to 60 (the stairs and the Mountains' steep ground), all in one biome.</summary>
    private sealed class HillWorld : WorldGenerator
    {
        public Heightmap.Biome Biome;
        public bool Ramp;
        public override float GetHeight(float x, float z) => Ramp
            ? 60f + 0.42f * Mathf.Clamp(x, -60f, 60f) + 0.5f * Mathf.Sin(z / 17f)
            : 60f + 3f * Mathf.Sin(x / 23f) * Mathf.Cos(z / 31f) + 0.8f * Mathf.Sin((x + z) / 11f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 4242;
    }

    /// <summary>A river 24 m wide with its bed at <see cref="Bed"/> between walls to 33 m, all in one biome.</summary>
    private sealed class RiverWorld : WorldGenerator
    {
        public Heightmap.Biome Biome;
        public float Bed = 28.5f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 100f || Mathf.Abs(wy) > 100f) return 20f;
            return Mathf.Abs(wx) < 12f ? Bed : 33f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 24f);
            width = weight > 0f ? 48f : 0f;
        }
        public override int GetSeed() => 77;
    }

    /// <summary>Flat ground at <see cref="Height"/>, all in one biome.</summary>
    private sealed class FlatWorld : WorldGenerator
    {
        public Heightmap.Biome Biome;
        public float Height = 29f;
        public override float GetHeight(float x, float z) => Height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 11;
    }

    // The shortest digits that read back as the same float, on every runtime: "R" gives the shortest on .NET Core but up to
    // nine digits on Mono and .NET Framework (2091.52417 for 2091.5242), so the approved table would differ by runtime.
    private static string F(float v)
    {
        for (int digits = 1; digits <= 9; digits++)
        {
            string s = v.ToString("G" + digits, CultureInfo.InvariantCulture);
            if (float.Parse(s, CultureInfo.InvariantCulture) != v) continue;
            return s.Contains("E") ? ((double)float.Parse(s, CultureInfo.InvariantCulture)).ToString("0.#########", CultureInfo.InvariantCulture) : s;
        }
        return v.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Crossings(List<RoadCrossing> found) => found.Count == 0 ? "none" : string.Join("+", found.Select(c =>
        $"{c.Kind}/{c.Style}/{F(Mathf.Round(c.FromBank.x * 100f) / 100f)}..{F(Mathf.Round(c.ToBank.x * 100f) / 100f)}"));

    /// <summary>Every biome value the game declares, and None.</summary>
    internal static IEnumerable<Heightmap.Biome> Biomes() =>
        new[] { Heightmap.Biome.None }.Concat(Enum.GetValues(typeof(Heightmap.Biome)).Cast<Heightmap.Biome>()
            .Where(b => b != Heightmap.Biome.None)).Distinct();

    // ---- The readers: the code that answers each value. A move renames a reader here; the expected table stays. ----

    /// <summary>The search as it prices steps here: a meander step on the gentle hills, and one step up the ramp (0.42) with its
    /// stair price and whether it is refused, read through the search's own step price (RoadPathfinder.RoadStepCost: the stair
    /// price and the steep-ground refusal are read there, on the search's cell biome). Rule values only: no route is searched
    /// (routes are pinned by the world runs).</summary>
    private string Search(Heightmap.Biome b)
    {
        var hills = new HillWorld { Biome = b };
        _scope.WithWorld(hills);
        // The meander on (the test defaults switch it off), at the game default.
        var gentle = new RoadPathfinder(hills, RoadRules.Plain) { Meander = 3f };
        float meander = gentle.MeanderCost(new Vector2(4f, 4f), new Vector2(12f, 4f), new Vector2i(1, 0), 0.05f, 8f);
        var ramp = new HillWorld { Biome = b, Ramp = true };
        _scope.WithWorld(ramp);
        var finder = new RoadPathfinder(ramp, RoadRules.Plain) { TerrainVariancePenalty = 0f };
        float cost = finder.RoadStepCost(new Vector2i(0, 0), new Vector2i(1, 0), 0, 0, out float stairCost, out _, out bool tooSteep, null, null);
        return $"stair={F(RoadRules.For(b).StairPrice)} meander={F(RoadRules.For(b).Meander)}"
            + $" meanderStep={F(meander)} rampStep={F(cost)} rampStair={F(stairCost)} rampSteep={tooSteep}";
    }

    private static string Water(Heightmap.Biome b, FlatWorld flat)
    {
        Vector2 p = new(3f, 4f);
        return $"shallow={RoadWater.Of(29f, 0f, flat, p)} unwaded={RoadWater.Of(29f, 0f, flat, p, wade: false)}"
            + $" floor={F(RoadWater.Floor(flat, p))} landing={F(RoadWater.LandingFloorFor(b))} onLand29.5={RoadWater.OnLand(flat, p, 29.5f)}";
    }

    private string River(Heightmap.Biome b, float bed)
    {
        var river = new RiverWorld { Biome = b, Bed = bed };
        _scope.WithWorld(river);
        var line = new List<Vector2> { new(-40f, 0f), new(40f, 0f) };
        List<Vector2>? path = new RoadPathfinder(river, RoadRules.Plain).FindPath(new Vector2(-80f, 0f), new Vector2(80f, 0f));
        return $"line={Crossings(RoadCrossingDetector.Detect(line, river, RoadRules.Plain, bridges: true))}"
            + $" pathCross={(path == null ? "none" : Crossings(RoadCrossingDetector.Detect(path, river, RoadRules.Plain, bridges: true)))}";
    }

    private static string Locations(Heightmap.Biome b)
    {
        Vector2 far = new(7777f, -7777f);
        return $"approachStairs={RoadNetworkGenerator.ApproachStairsAt(far, null, TestRecord.Current)} offLevel={RoadNetworkGenerator.OffLevelAllowed(far, null, TestRecord.Current)}"
            + $" needsPlacing={PlacedLocations.NeedsPlacing("SnapshotLocation", false, false, b, null)}"
            + $" placesFirst={PlacedLocations.PlacesFirst("SnapshotLocation", false, false, b, null)}"
            + $" allowed={RoadRules.Default.Allows(b)}";
    }

    private static string Kits(Heightmap.Biome b, FlatWorld flat)
    {
        var line = new List<Vector2> { new(0f, 0f), new(20f, 0f) };
        var bridge = new RoadCrossing { Kind = CrossingKind.Bridge, FromBank = new Vector2(0f, 0f), ToBank = new Vector2(40f, 0f), Center = new Vector2(20f, 0f) };
        return $"line={StairKit.ForLine(line, (x, z) => flat.GetBiome(x, z)).Name}"
            + $" mistKit={StairKit.MistlandsKitBelongs(b)} stoneOverWood={StairKit.StoneOverWoodBelongs(b)}"
            + $" dvergr={BridgeStructures.Fits(BridgeStructures.Kit.DvergrWood, bridge, flat, TestRecord.Current)} rail={BridgeStructures.Fits(BridgeStructures.Kit.WoodRail, bridge, flat, TestRecord.Current)}"
            + $" stoneBelongs={BridgeStructures.StoneBelongs(bridge, flat)} vines={RoadRules.For(b).Vines}"
            + $" customKits={string.Join(",", RoadRules.For(b).CustomBridgeKits.Select(k => k.MinWorldRadius > 0f ? $"{k.Id}@{k.MinWorldRadius}" : k.Id))}";
    }

    private static string Looks(Heightmap.Biome b) =>
        $"face={F(RoadEarthworkNoise.FaceBump(new Vector2(13.7f, 4.2f), 0.5f, 3f, 10f))}"
        + $" ridge={(RoadRules.For(b).Ridge?.Of(RoadRidges.Kind.Ridge) is { } o ? F(o.Depth(TestRecord.Current)) + "/" + F(o.Long) : "none")}"
        + $"{(RoadRules.For(b).Ridge?.Of(RoadRidges.Kind.Trench) is { } t ? " trench=" + F(t.Depth(TestRecord.Current)) + "/" + F(t.DeepFor) + "/" + F(t.Long) + (t.ViaductReach == null ? "/any" : "/viaduct") : "")}";

    private List<string> Read()
    {
        var lines = new List<string>();
        foreach (Heightmap.Biome b in Biomes())
        {
            string search = Search(b);
            // Knee deep (a ford everywhere), deeper than wading but unsailable (a swamp's ford, a bridge elsewhere), sailable.
            string rivers = $"bed29.5 {River(b, 29.5f)} | bed28.9 {River(b, 28.9f)} | bed27 {River(b, 27f)}";
            var flat = new FlatWorld { Biome = b };
            _scope.WithWorld(flat);
            lines.Add($"{b}: {search} | {Water(b, flat)} | {rivers} | {Locations(b)} | {Kits(b, flat)} | {Looks(b)}");
        }
        return lines;
    }

    [Fact]
    public void EveryBiomeValueIsAsApproved()
    {
        List<string> actual = Read();
        var wrong = new StringBuilder();
        for (int i = 0; i < Math.Max(actual.Count, BiomeRulesSnapshot.Expected.Length); i++)
        {
            string a = i < actual.Count ? actual[i] : "(none)", e = i < BiomeRulesSnapshot.Expected.Length ? BiomeRulesSnapshot.Expected[i] : "(none)";
            if (a != e) wrong.Append("expected ").Append(e).Append('\n').Append("actual   ").Append(a).Append('\n');
        }
        if (wrong.Length > 0) _out.WriteLine(string.Join("\n", actual.Select(l => "        \"" + l + "\",")));
        Assert.True(wrong.Length == 0, "A biome's value changed (BiomeRulesSnapshot is the approved table; change it only with an approved rule):\n" + wrong);
    }
}
