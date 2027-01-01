using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The stone kit (BridgeLayout.SolveStone): the hand-built half bridge, mirrored, piece for piece; its 6 m unit repeated over
/// a longer deck and the spans that are not whole units; piers to the ground and the support limit; taller ends stepping the
/// railing down; ends met level or landed on a row; snap points; ruin; the biomes, the pick and the ship's way.
/// </summary>
public sealed class StoneBridgeTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    // The fixtures here are kits' structure cases whose water only raises a deck (standing it just under the deck, over ground
    // above the sea) or lies under a valley deepened past the sea: none is water a ship is meant to sail, so no lane off a
    // river here (BridgeLayout.DeepWaterLanes; ShipGapTests has the lanes, river or not).
    public StoneBridgeTests() { RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = false }; RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); }
    public void Dispose() { RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = true }; RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    /// <summary>
    /// The hand-built half (pieces.txt, 89 stone pieces), in the bridge's frame: prefab, along the deck from the full
    /// bridge's centre (the half's deck end opposite its stairs, where it is mirrored), across it (to the right of the deck's
    /// heading), height, yaw relative to the deck's heading. Its railing stands about 0.03 m off the deck's edges, as
    /// placed.
    /// </summary>
    private static readonly string[] ReferenceHalf =
    {
        "stone_arch 1.00 -1.97 34.33 270.0",
        "stone_arch 1.00 -1.51 33.33 270.0",
        "stone_arch 1.00 -0.50 33.33 270.0",
        "stone_arch 1.00 0.49 33.33 270.0",
        "stone_arch 1.00 1.50 33.33 270.0",
        "stone_arch 1.00 2.02 34.33 270.0",
        "stone_arch 5.00 -1.98 34.33 90.0",
        "stone_arch 5.00 -1.50 33.33 90.0",
        "stone_arch 5.00 -0.51 33.33 90.0",
        "stone_arch 5.00 0.49 33.33 90.0",
        "stone_arch 5.00 1.50 33.33 90.0",
        "stone_arch 5.00 2.02 34.33 90.0",
        "stone_arch 6.99 0.49 33.33 270.0",
        "stone_arch 6.99 2.02 34.33 270.0",
        "stone_arch 7.00 -1.97 34.33 270.0",
        "stone_arch 7.00 -1.51 33.33 270.0",
        "stone_arch 7.00 -0.50 33.33 270.0",
        "stone_arch 7.00 1.49 33.33 270.0",
        "stone_floor_2x2 1.00 -1.00 34.33 90.0",
        "stone_floor_2x2 1.00 1.00 34.33 90.0",
        "stone_floor_2x2 3.00 1.00 34.33 90.0",
        "stone_floor_2x2 3.01 -1.00 34.33 90.0",
        "stone_floor_2x2 5.00 -1.00 34.33 90.0",
        "stone_floor_2x2 5.00 0.99 34.33 90.0",
        "stone_floor_2x2 6.99 -1.00 34.33 270.0",
        "stone_floor_2x2 7.00 1.00 34.33 270.0",
        "stone_floor_2x2 9.00 -1.00 34.33 270.0",
        "stone_floor_2x2 9.00 0.99 34.33 270.0",
        "stone_pillar 10.49 -1.51 32.83 0.0",
        "stone_pillar 10.50 -0.51 32.83 0.0",
        "stone_pillar 10.50 0.49 32.83 0.0",
        "stone_pillar 10.50 1.50 32.83 0.0",
        "stone_pillar 11.50 -1.51 32.83 0.0",
        "stone_pillar 11.50 -0.50 32.83 0.0",
        "stone_pillar 11.51 0.49 32.83 0.0",
        "stone_stair 11.00 -1.00 33.83 0.0",
        "stone_stair 11.00 1.00 33.83 0.0",
        "stone_wall_2x1 0.00 -1.97 35.33 90.0",
        "stone_wall_2x1 0.00 2.03 35.33 90.0",
        "stone_wall_2x1 2.00 -1.98 35.33 90.0",
        "stone_wall_2x1 2.00 2.02 35.33 90.0",
        "stone_wall_2x1 2.50 -1.00 28.33 180.0",
        "stone_wall_2x1 2.50 -1.00 30.33 0.0",
        "stone_wall_2x1 2.50 -1.00 32.33 180.0",
        "stone_wall_2x1 2.50 1.00 29.33 0.0",
        "stone_wall_2x1 2.50 1.00 31.33 180.0",
        "stone_wall_2x1 2.50 1.00 33.33 0.0",
        "stone_wall_2x1 3.00 -1.97 34.33 90.0",
        "stone_wall_2x1 3.00 -1.51 29.33 90.0",
        "stone_wall_2x1 3.00 -1.51 31.33 90.0",
        "stone_wall_2x1 3.00 -1.51 33.33 270.0",
        "stone_wall_2x1 3.00 -0.50 29.33 90.0",
        "stone_wall_2x1 3.00 -0.50 31.33 90.0",
        "stone_wall_2x1 3.00 -0.50 33.33 270.0",
        "stone_wall_2x1 3.00 1.49 28.33 270.0",
        "stone_wall_2x1 3.00 1.49 30.33 90.0",
        "stone_wall_2x1 3.00 1.49 32.33 270.0",
        "stone_wall_2x1 3.00 2.03 34.33 90.0",
        "stone_wall_2x1 3.01 0.49 28.33 270.0",
        "stone_wall_2x1 3.01 0.49 30.33 90.0",
        "stone_wall_2x1 3.01 0.49 32.33 270.0",
        "stone_wall_2x1 3.50 -1.00 30.33 0.0",
        "stone_wall_2x1 3.50 -1.00 32.33 180.0",
        "stone_wall_2x1 3.50 0.99 29.33 0.0",
        "stone_wall_2x1 3.50 0.99 31.33 180.0",
        "stone_wall_2x1 3.50 0.99 33.33 0.0",
        "stone_wall_2x1 4.00 -1.97 35.33 90.0",
        "stone_wall_2x1 4.00 2.02 35.33 90.0",
        "stone_wall_2x1 6.00 -1.98 35.33 90.0",
        "stone_wall_2x1 6.00 2.02 35.33 90.0",
        "stone_wall_2x1 8.00 -1.98 35.33 90.0",
        "stone_wall_2x1 8.00 2.02 35.33 90.0",
        "stone_wall_2x1 8.50 -1.01 32.33 180.0",
        "stone_wall_2x1 8.50 1.00 31.33 180.0",
        "stone_wall_2x1 8.50 1.00 33.33 0.0",
        "stone_wall_2x1 9.00 -1.98 34.33 90.0",
        "stone_wall_2x1 9.00 -1.51 31.33 90.0",
        "stone_wall_2x1 9.00 -1.51 33.33 270.0",
        "stone_wall_2x1 9.00 -0.51 31.33 90.0",
        "stone_wall_2x1 9.00 -0.51 33.33 270.0",
        "stone_wall_2x1 9.00 0.49 32.33 270.0",
        "stone_wall_2x1 9.00 1.50 32.33 270.0",
        "stone_wall_2x1 9.00 2.02 34.33 90.0",
        "stone_wall_2x1 9.50 -1.00 32.33 180.0",
        "stone_wall_2x1 9.50 1.00 33.33 0.0",
        "stone_wall_2x1 10.00 -1.97 35.33 90.0",
        "stone_wall_2x1 10.01 2.02 35.33 90.0",
        "stone_wall_2x1 11.00 -1.98 34.33 90.0",
        "stone_wall_2x1 11.00 2.02 34.33 90.0",
    };

    /// <summary>The three pieces of its courses the hand build left out and the kit lays: a pier's and the bank pier's
    /// lowest course each one block short, the footing one pillar short.</summary>
    private static readonly string[] HandLeftOut =
    {
        "stone_wall_2x1 3.50 -1.00 28.33 0.0",
        "stone_wall_2x1 9.50 1.00 31.33 0.0",
        "stone_pillar 11.50 1.50 32.83 0.0",
    };

    /// <summary>The course the kit sinks under each bank pier that the hand build did not lay: a pier's lowest course ends sunk
    /// 0.25 m under its lowest ground (StairSupport.Bury), as a staircase's wall does, not within 0.15 m above it. On the
    /// reference's ground the bank piers' fourth course (the ground is 31 m, the third course's foot 30.83 m) is laid.</summary>
    private static readonly string[] SunkUnderTheBank =
    {
        "stone_wall_2x1 8.50 -1.00 30.33 0.0",
        "stone_wall_2x1 9.00 0.50 30.33 90.0",
        "stone_wall_2x1 9.00 1.50 30.33 90.0",
    };

    // ------------------------------------------------------------- the worlds

    /// <summary>
    /// The reference's ground, by the distance along the deck from its centre, flat across it: the bed at 28 m under the
    /// arches and the inner piers (six courses), 31 m under the bank piers (three courses), rising to 33.7 m by the stairs,
    /// whose one step lands there. A Black Forest world, no river. <see cref="Bank"/>: past the deck's ends, its own ground
    /// instead (taller ends); <see cref="Drop"/> lowers the bed under the arches and the inner piers.
    /// </summary>
    internal sealed class ReferenceWorld : WorldGenerator
    {
        public Func<float, float>? Bank;
        public float Drop;
        public Heightmap.Biome Biome = Heightmap.Biome.BlackForest;
        public int Seed = 76;

        public override float GetHeight(float wx, float wy)
        {
            float a = Mathf.Abs(wx);
            if (a > 10f && Bank != null) return Bank(a);
            if (a <= 7f) return 28f - Drop;
            if (a < 8f) return Mathf.Lerp(28f - Drop, 31f, a - 7f);
            if (a <= 10f) return 31f;
            return Mathf.Lerp(31f, 33.7f, (a - 10f) * 2f);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => Seed;
    }

    /// <summary>The reference crossing: 20 m along +x, deck centre at the origin, the walking surface at 34.83 m as built
    /// (the water put 0.5 m under it, the layout taking its deck from the banks or the water).</summary>
    private (RoadCrossing c, ReferenceWorld w) Reference()
    {
        var w = new ReferenceWorld();
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        return (c, w);
    }

    private const float Deck = 34.83f;

    /// <summary>A valley <see cref="Half"/> each side of the origin along x, its bed at <see cref="Bed"/>, the banks beyond at
    /// <see cref="Bank"/>; with <see cref="River"/>, a river over the whole bed.</summary>
    private sealed class ValleyWorld : WorldGenerator
    {
        public float Half = 16f, Bed = 28f, Bank = 33.7f;
        public bool River;
        public Heightmap.Biome Biome = Heightmap.Biome.BlackForest;
        public int Seed = 76;

        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) < Half ? Bed : Bank;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => Seed;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = River && Mathf.Abs(wx) < Half ? 1f : 0f;
            width = 2f * Half;
        }
    }

    /// <summary>A bridge over <paramref name="w"/>'s valley bank to bank, its deck at 34.83 m.</summary>
    private RoadCrossing Valley(ValleyWorld w)
    {
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-w.Half, 0f), new Vector2(w.Half, 0f), w.Bed, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        return c;
    }

    /// <summary>The ruins of a valley's bridge (<see cref="Valley"/>) by seed, solved once for the tests that count them:
    /// <see cref="TheStoneKitRuinsAtTheSharedProfileWithOnlyJumpableGaps"/> and the 76 m row of
    /// <see cref="TheRailingIsLostAtTheCourseShare"/> each solved the same 300 ruins of the same deck (15 s under Mono). The
    /// solve reads its crossing, its world and the seed, the valley is named by every field of its world, and the tests only
    /// count the pieces.</summary>
    private static readonly Dictionary<string, Dictionary<int, List<StructurePiece>>> s_ruins = new();

    private static List<StructurePiece> Ruined(RoadCrossing c, ValleyWorld w, int seed)
    {
        string valley = FormattableString.Invariant($"{w.Half:R} {w.Bed:R} {w.Bank:R} {w.River} {w.Biome} {w.Seed} {c.WaterLevel:R}");
        if (!s_ruins.TryGetValue(valley, out var ruins)) s_ruins[valley] = ruins = new Dictionary<int, List<StructurePiece>>();
        if (!ruins.TryGetValue(seed, out var ruined)) ruins[seed] = ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
        return ruined;
    }

    /// <summary>A shallow ford 12 m between banks at 30 m, its bed at 29 m: a span's deck 1 m over the higher bank, at 31 m.</summary>
    private sealed class FordWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) < 6f ? 29f : 30f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Swamp;
        public override int GetSeed() => 76;
    }

    private (RoadCrossing c, FordWorld w) FordSpan()
    {
        var w = new FordWorld();
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-6f, 0f), new Vector2(6f, 0f), 29f, new Vector2(0f, 0f), 0f, CrossingKind.Ford, FordStyle.Span);
        c.WaterLevel = 29.5f;
        return (c, w);
    }

    /// <summary>Banks falling away from the deck's ends a little faster than a step (0.58 in 1), to 4.5 m under the deck:
    /// a run of several steps.</summary>
    private static float TallBank(float a) => Mathf.Max(Deck - 0.58f * (a - 10f), Deck - 4.5f);

    // --------------------------------------------------------------- the frame

    private readonly struct FramePiece
    {
        public readonly string Prefab;
        public readonly Vector3 At;   // along, across, height
        public readonly float Yaw;
        public FramePiece(string prefab, Vector3 at, float yaw) { Prefab = prefab; At = at; Yaw = yaw; }
        public override string ToString() => FormattableString.Invariant($"{Prefab} ({At.x:F2}, {At.y:F2}, {At.z:F2}) yaw {Yaw:F0}");
    }

    private static FramePiece Parse(string line)
    {
        string[] f = line.Split(' ');
        float F(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
        return new FramePiece(f[0], new Vector3(F(1), F(2), F(3)), F(4));
    }

    /// <summary>A planned piece in the crossing's frame (deck heading +x: along = x, across to its right = -z).</summary>
    private static FramePiece Frame(StructurePiece p) =>
        new(p.Prefab, new Vector3(p.Position.x, -p.Position.z, p.Position.y), p.YawDegrees - 90f);

    /// <summary>A piece mirrored about the deck's middle (along 0): turned half round.</summary>
    private static FramePiece Mirror(FramePiece p) => new(p.Prefab, new Vector3(-p.At.x, p.At.y, p.At.z), p.Yaw + 180f);

    /// <summary>Yaws a piece cannot be told apart at: a floor or a pillar turned a quarter, a block half round.</summary>
    private static bool SameYaw(string prefab, float a, float b)
    {
        float period = prefab is BridgeLayout.StoneFloorPrefab or BridgeLayout.StonePillarPrefab ? 90f
            : prefab == BridgeLayout.StonePierBlock ? 180f : 360f;
        float d = ((a - b) % period + period) % period;
        return Mathf.Min(d, period - d) < 0.5f;
    }

    /// <summary>Each expected piece matched to one planned piece of its prefab and yaw, nearest first; returns the largest
    /// distance, and fails on any piece left over on either side.</summary>
    private static float Match(IEnumerable<FramePiece> expected, List<StructurePiece> plan, float tolerance)
    {
        var left = plan.Select(Frame).ToList();
        var unmatched = new List<string>();
        float worst = 0f;
        foreach (FramePiece e in expected)
        {
            int best = -1;
            float bestD = float.MaxValue;
            for (int i = 0; i < left.Count; i++)
            {
                if (left[i].Prefab != e.Prefab || !SameYaw(e.Prefab, left[i].Yaw, e.Yaw)) continue;
                float d = Vector3.Distance(left[i].At, e.At);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0 || bestD > tolerance) { unmatched.Add("missing " + e + (best >= 0 ? $", nearest {left[best]}" : "")); continue; }
            worst = Mathf.Max(worst, bestD);
            left.RemoveAt(best);
        }
        unmatched.AddRange(left.Select(p => "extra " + p));
        Assert.True(unmatched.Count == 0, string.Join("\n", unmatched));
        return worst;
    }

    private static string Key(StructurePiece p) => FormattableString.Invariant($"{p.Prefab} {p.Position.x:F2} {p.Position.y:F2} {p.Position.z:F2}");

    /// <summary>Every piece on another's snap point (within 2 cm), as a player's hammer puts it.</summary>
    private static void AssertEverySnaps(List<StructurePiece> plan, string what)
    {
        plan = plan.Where(Standing).ToList();
        var snaps = plan.Select(BridgeLayout.SnapPoints).ToList();
        var loose = new List<string>();
        for (int i = 0; i < plan.Count; i++)
        {
            Assert.NotEmpty(snaps[i]);
            bool met = false;
            for (int j = 0; j < plan.Count && !met; j++)
                if (j != i)
                    met = snaps[i].Any(a => snaps[j].Any(b => Vector3.Distance(a, b) < 0.02f));
            if (!met) loose.Add(Frame(plan[i]).ToString());
        }
        Assert.True(loose.Count == 0, $"{what}: pieces on no neighbour's snap point:\n" + string.Join("\n", loose));
    }

    /// <summary>A piece of the bridge as it stands: not one of its ruin's fallen pieces on the ground under it
    /// (BridgeLayout.EmitFallen), which lie apart from it.</summary>
    private static bool Standing(StructurePiece p) => p.Kind != StructurePieceKind.Debris;

    private static bool IsPierBlock(StructurePiece p) => Standing(p) && p.Prefab == BridgeLayout.StonePierBlock && p.Position.y < Deck - 1f;
    private static bool IsUnderArch(StructurePiece p) => Standing(p) && p.Prefab == BridgeLayout.StoneArchPrefab && p.Position.y < Deck - 1f;
    /// <summary>A deck end's strip: a block laid across a lane, level with the floors.</summary>
    private static bool IsStrip(StructurePiece p) => IsStrip(p, Deck);
    private static bool IsStrip(StructurePiece p, float deck) =>
        p.Prefab == BridgeLayout.StonePierBlock && Mathf.Abs(p.Position.y - (deck - 0.5f)) < 0.01f && Mathf.Abs(Mathf.Abs(p.Position.z) - 1f) < 0.01f;

    // ---------------------------------------------------------- the reference

    /// <summary>
    /// The hand-built half and its mirror (one top course block over the middle, shared), with the three blocks the hand
    /// build left out of its lowest courses and the bank piers' course sunk under the ground (<see cref="SunkUnderTheBank"/>), is the stone kit on the reference's ground, piece for piece:
    /// ten bays (a pier, two arches, a pier, ...), the walking surface the network's deck, one step down at each end on its
    /// footing, and the deck a floor a lane on each bay, as the hand build laid it, ten a lane and no part floor.
    /// </summary>
    [Fact]
    public void TheStoneKitIsTheHandBuiltHalfMirrored()
    {
        var (c, w) = Reference();
        var half = ReferenceHalf.Concat(HandLeftOut).Concat(SunkUnderTheBank).Select(Parse).ToList();
        Assert.Equal(95, half.Count);
        var whole = new List<FramePiece>(half);
        foreach (FramePiece p in half.Select(Mirror))
            if (!whole.Any(q => q.Prefab == p.Prefab && Vector3.Distance(q.At, p.At) < 0.1f)) whole.Add(p);
        Assert.Equal(2 * 95 - 2, whole.Count);
        Assert.Equal(20, whole.Count(p => p.Prefab == BridgeLayout.StoneFloorPrefab));

        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        var plan = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        // An end's step is the deck flight's (StructureEnds.ShortFlight, a staircase), not the kit's: the hand
        // build's step, its footing and the railing beside it (along past the deck's ends at +-10, and the top course's last block
        // over the end, which would stand half over the step) are not the kit's to lay: its railing ends as at an end met level.
        float worst = Match(whole.Where(p => Mathf.Abs(p.At.x) < 9.99f || (Mathf.Abs(p.At.x) < 10.01f && p.At.z < Deck)), plan, 0.05f);
        Assert.True(worst < 0.04f, $"worst piece {worst:F3} m off");
        // The deck: floors on the bays (along -9 .. 9 m from the middle), no part floor.
        var deck = new List<FramePiece>();
        for (int j = 0; j < 10; j++)
            foreach (float across in new[] { -1f, 1f })
                deck.Add(new FramePiece(BridgeLayout.StoneFloorPrefab, new Vector3(-9f + 2f * j, across, Deck - 0.5f), 0f));
        Match(deck, plan.Where(p => p.Prefab == BridgeLayout.StoneFloorPrefab || IsStrip(p)).ToList(), 0.01f);

        var P = BridgeLayout.StoneBay.Pier;
        var N = BridgeLayout.StoneBay.ArchNear;
        var F = BridgeLayout.StoneBay.ArchFar;
        Assert.Equal(new[] { P, N, F, P, N, F, P, N, F, P }, BridgeLayout.StoneBays(10));
        Assert.Equal(Deck, BridgeStructures.DeckHeight(c, w, TestRecord.Current), 3);
        Assert.All(plan.Where(p => p.Prefab == BridgeLayout.StoneFloorPrefab), p => Assert.Equal(Deck - 0.5f, p.Position.y, 3));
        var (near, far) = BridgeStructures.Ends(c, w, TestRecord.Current);
        Assert.Equal((1, 1), (near.Steps, far.Steps));
    }

    /// <summary>
    /// A stone deck is laid in whole floors (stone_floor_2x2) from end to end, its ends included: a deck is whole 2 m bays,
    /// a floor a lane on each, so no part floor (a stone_wall_2x1 laid flat) is ever needed. Every deck length the kit
    /// lays, 8 to 80 m, complete and ruined, over a valley, a river's opening and as a ford's span: no block at the floors'
    /// level on the deck, and the complete deck has a floor a lane on every bay not open over a river.
    /// </summary>
    [Fact]
    public void AStoneDeckIsWholeFloorsEndToEnd()
    {
        void Check(RoadCrossing c, WorldGenerator w, string what)
        {
            float deck = BridgeStructures.DeckHeight(c, w, TestRecord.Current);
            int bays = BridgeLayout.Bays(c.Width);
            var layout = BridgeLayout.StoneBays(bays);
            if (layout == null || !BridgeLayout.StoneNavigationBays(c, w, layout, out int first, out int count)) return;
            int opened = Mathf.Max(0, count - 2 * BridgeLayout.StoneGapHalfArches);
            var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
            Assert.True(complete.Count > 0, what);
            Assert.Equal(2 * (bays - opened), complete.Count(p => p.Prefab == BridgeLayout.StoneFloorPrefab && Mathf.Abs(p.Position.y - (deck - 0.5f)) < 0.01f));
            foreach (var plan in new[] { complete }.Concat(Enumerable.Range(1, 5).Select(seed => BridgeLayout.SolveStone(c, w, seed, TestRecord.Current))))
                Assert.DoesNotContain(plan, p => IsStrip(p, deck));
        }
        for (float half = 4f; half <= 40f; half += 1f)
        {
            var w = new ValleyWorld { Half = half };
            Check(Valley(w), w, $"valley {2f * half} m");
        }
        foreach (float half in new[] { 12f, 16f, 20f })
        {
            var (c, w) = River(half);
            Check(c, w, $"river {2f * half} m");
        }
        var (fc, fw) = FordSpan();
        Check(fc, fw, "ford span");
        // A floor over a 6 m opening's open bay rests on the two crowns either side: the support rule holds such a deck with
        // its piers at their limit (nine courses) as with shorter ones.
        foreach (float bed in new[] { 28f, 26f, 25.5f })
        {
            var w = new ValleyWorld { Half = 38f, Bed = bed };
            var c = Valley(w);
            Assert.Contains(BridgeLayout.StoneBay.Open, BridgeLayout.StoneBays(BridgeLayout.Bays(c.Width))!);
            Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current), $"bed {bed}");
            BridgeStructures.SupportCheck read = BridgeStructures.CheckSupport(c, w, BridgeStructures.Kit.Stone, TestRecord.Current);
            Assert.True(read.Holds, BridgeStructures.SupportLine(c, read, "read"));
        }
    }

    // ------------------------------------------------------------ snap points

    /// <summary>
    /// Every piece, complete and ruined, on the reference, with taller ends, with piers at the support limit, with an end
    /// met level and one landed on a row, over a long valley and as a ford's span, has a snap point on a snap point of
    /// another piece: floors on arches and piers, arches on piers and on each other's crowns, the courses on each other,
    /// the railing along itself, steps on their footing, pillars stacked.
    /// </summary>
    [Theory]
    [InlineData("reference")]
    [InlineData("tall ends")]
    [InlineData("high deck")]
    [InlineData("met level, landed")]
    [InlineData("long")]
    [InlineData("ford span")]
    public void EveryPieceSnapsToANeighbour(string ground)
    {
        RoadCrossing c;
        WorldGenerator w;
        if (ground == "long") { var v = new ValleyWorld { Half = 23f }; c = Valley(v); w = v; }
        else if (ground == "ford span") (c, w) = FordSpan();
        else
        {
            var (rc, rw) = Reference();
            if (ground != "reference" && ground != "high deck") rw.Bank = TallBank;
            if (ground == "high deck") rw.Drop = 2.5f;
            if (ground == "met level, landed") MetEnds.Set(rc, rw, fromLevel: true, toRow: 2);
            c = rc;
            w = rw;
        }
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        Assert.NotEmpty(complete);
        AssertEverySnaps(complete, ground + ", complete");
        for (int seed = 1; seed <= 40; seed++)
            AssertEverySnaps(BridgeLayout.SolveStone(c, w, seed, TestRecord.Current), $"{ground}, seed {seed}");
    }

    // ------------------------------------------------------------ the unit

    /// <summary>
    /// The bays for every deck from 2 to 80 m: symmetrical about the middle, a pier bay at each end, every opening its two
    /// arch bays (near half, far half) between piers, 4 m, or 6 m with an open bay between them; the piers between openings
    /// one bay but for at most a middle one of two, the end piers alike. Decks of 3 k + 1 bays (8, 14, 20 ... m) are whole
    /// 4 m units; most others are made up in 6 m openings with no pier widened: 10, 18, 22, 24 m. None for 2, 4 and 6 m.
    /// </summary>
    [Fact]
    public void EveryDeckLengthIsLaidSymmetricallyInWholeArches()
    {
        var P = BridgeLayout.StoneBay.Pier;
        var N = BridgeLayout.StoneBay.ArchNear;
        var F = BridgeLayout.StoneBay.ArchFar;
        var O = BridgeLayout.StoneBay.Open;
        for (int bays = 1; bays <= 40; bays++)
        {
            var layout = BridgeLayout.StoneBays(bays);
            if (bays is 1 or 2 or 3) { Assert.Null(layout); continue; }
            Assert.NotNull(layout);
            Assert.Equal(bays, layout!.Length);
            BridgeLayout.StoneBay Mirrored(BridgeLayout.StoneBay b) => b == N ? F : b == F ? N : b;
            for (int j = 0; j < bays; j++)
            {
                Assert.Equal(layout[j], Mirrored(layout[bays - 1 - j]));
                if (layout[j] == N)
                {
                    Assert.Equal(P, layout[j - 1]);
                    int k = layout[j + 1] == O ? j + 2 : j + 1;
                    Assert.Equal(F, layout[k]);
                    Assert.Equal(P, layout[k + 1]);
                }
                if (layout[j] == O) Assert.Equal((N, F), (layout[j - 1], layout[j + 1]));
            }
            // Runs of pier bays: the ends alike, between openings one bay, or two at the middle.
            var runs = new List<int>();
            for (int j = 0; j < bays; j++)
            {
                if (layout[j] != P) continue;
                int n = 0;
                while (j < bays && layout[j] == P) { n++; j++; }
                runs.Add(n);
            }
            Assert.True(runs.Count >= 2, $"{bays} bays: no opening");
            Assert.Equal(runs[0], runs[runs.Count - 1]);
            var inner = runs.Skip(1).Take(runs.Count - 2).ToList();
            Assert.True(inner.Count(n => n == 2) <= 1 && inner.All(n => n is 1 or 2), $"{bays} bays: inner piers {string.Join(",", inner)}");
            if (bays % 3 == 1) Assert.True(runs.All(n => n == 1) && !layout.Contains(O), $"{bays} bays: whole units with a wide pier or a 6 m opening");
        }
        Assert.Equal(new[] { P, N, O, F, P }, BridgeLayout.StoneBays(5));
        Assert.Equal(new[] { P, N, F, P, N, O, F, P, N, F, P }, BridgeLayout.StoneBays(11));
        Assert.Equal(new[] { P, P, N, F, P, P }, BridgeLayout.StoneBays(6));
        foreach (int bays in new[] { 5, 9, 11, 12 })
            Assert.True(BridgeLayout.StoneBays(bays)!.Count(b => b == P) == BridgeLayout.StoneBays(bays)!.Count(b => b == N) + 1, $"{bays} bays: a pier widened");
    }

    /// <summary>
    /// A 48 m deck (24 bays: seven openings, the two either side of the middle one 6 m) repeats the reference's unit: a pier
    /// between openings, two arches in each, their tall ends on the piers, an open bay between the long openings' arches,
    /// each pier's courses down to the bed; over an open bay no railing beside the deck, its floors and the top course
    /// carried over it on the two crowns either side.
    /// </summary>
    [Fact]
    public void ALongerSpanRepeatsTheUnitWithItsLongOpeningsNearTheMiddle()
    {
        var w = new ValleyWorld { Half = 24f };
        var c = Valley(w);
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        var plan = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current).Select(p => (p, f: Frame(p))).ToList();
        int Bay(FramePiece f) => Mathf.FloorToInt((f.At.x + 24f) / 2f);
        var pierBays = plan.Where(x => IsPierBlock(x.p)).Select(x => Bay(x.f)).Distinct().OrderBy(b => b).ToArray();
        Assert.Equal(new[] { 0, 3, 6, 10, 13, 17, 20, 23 }, pierBays);
        foreach (var (near, far) in new[] { (1, 2), (4, 5), (7, 9), (11, 12), (14, 16), (18, 19), (21, 22) })
        {
            // The near half's tall end on the pier before it (yaw +90: its local x toward the near end), the far half's on
            // the pier after it.
            Assert.Equal(4, plan.Count(x => IsUnderArch(x.p) && Bay(x.f) == near && SameYaw(x.p.Prefab, x.f.Yaw, 90f)));
            Assert.Equal(4, plan.Count(x => IsUnderArch(x.p) && Bay(x.f) == far && SameYaw(x.p.Prefab, x.f.Yaw, 270f)));
        }
        Assert.Equal(7 * 2 * 4, plan.Count(x => IsUnderArch(x.p)));
        foreach (int open in new[] { 8, 15 })
        {
            Assert.DoesNotContain(plan, x => Bay(x.f) == open && x.p.Prefab != BridgeLayout.StoneFloorPrefab && x.f.At.z < Deck);   // nothing under the deck, no railing beside it
            float a = -24f + 2f * open;
            // A floor a lane on the open bay, resting on the two crowns either side; the top course centred on each crown.
            Assert.Equal(2, plan.Count(x => x.p.Prefab == BridgeLayout.StoneFloorPrefab && Mathf.Abs(x.f.At.x - (a + 1f)) < 0.01f));
            foreach (float along in new[] { a, a + 2f })
                Assert.Equal(2, plan.Count(x => x.p.Prefab == BridgeLayout.StonePierBlock && x.f.At.z > Deck && Mathf.Abs(x.f.At.x - along) < 0.01f));
        }
        // Every pier's courses: the top one level with the arches, the lowest with its foot in the bed (28 m): six.
        foreach (int bay in pierBays)
        {
            var heights = plan.Where(x => IsPierBlock(x.p) && Bay(x.f) == bay).Select(x => x.f.At.z).Distinct().OrderByDescending(z => z).ToList();
            Assert.Equal(Enumerable.Range(0, 6).Select(k => Deck - 1.5f - k), heights, new FloatNear());
        }
    }

    /// <summary>
    /// A floor over a 6 m opening's open bay, read by the support rule (BridgeStructures.CheckSupport's reading, ViaductSupport):
    /// it rests between the two crowns either side, and is carried by the game's rule for two support points opposite each
    /// other (SupportGraph.OppositeDegrees: their mean, each at the vertical loss over the reach to its arch), the derivation
    /// of BridgeSupportEstimates.StoneFloorBetweenCrownsFactor. With the piers at their limit (nine courses), no such floor falls, and
    /// each keeps that factor of the arches it rests on.
    /// </summary>
    [Fact]
    public void AFloorOverASixMetreOpeningsOpenBayIsCarriedBetweenTheTwoCrowns()
    {
        var w = new ValleyWorld { Half = 38f, Bed = 25.5f };
        var c = Valley(w);
        BridgeLayout.StoneBay[] bays = BridgeLayout.StoneBays(BridgeLayout.Bays(c.Width))!.ToArray();
        int[] open = Enumerable.Range(0, bays.Length).Where(i => bays[i] == BridgeLayout.StoneBay.Open).ToArray();
        Assert.NotEmpty(open);
        BridgeStructures.SupportCheck check = BridgeStructures.CheckSupport(c, w, BridgeStructures.Kit.Stone, TestRecord.Current);
        Assert.True(check.Holds, BridgeStructures.SupportLine(c, check, "read"));
        var held = ViaductSupport.Of(w, BridgeLayout.SolveStoneComplete(c, w, w.GetSeed(), TestRecord.Current), TestRecord.Current);
        int Bay(StructurePiece p) => Mathf.FloorToInt((Frame(p).At.x + c.Width / 2f) / 2f);
        int floors = 0;
        foreach (int bay in open)
        {
            var arches = held.Where(h => h.Piece.Prefab == BridgeLayout.StoneArchPrefab && (Bay(h.Piece) == bay - 1 || Bay(h.Piece) == bay + 1)).ToList();
            Assert.NotEmpty(arches);
            float least = arches.Min(h => h.Support), most = arches.Max(h => h.Support);
            foreach (var floor in held.Where(h => h.Piece.Prefab == BridgeLayout.StoneFloorPrefab && Bay(h.Piece) == bay))
            {
                floors++;
                string line = FormattableString.Invariant($"bay {bay}: floor at {Frame(floor.Piece)} support {floor.Support:F1} (min {floor.Min:F0}), arches {least:F1}..{most:F1}, factor {BridgeSupportEstimates.StoneFloorBetweenCrownsFactor:F3}");
                Assert.False(floor.Falls, line);
                Assert.True(floor.Support >= least * BridgeSupportEstimates.StoneFloorBetweenCrownsFactor - 0.5f
                    && floor.Support <= most * BridgeSupportEstimates.StoneFloorBetweenCrownsFactor + 0.5f, line);
            }
        }
        Assert.True(floors >= 2 * open.Length, $"{floors} floor(s) over {open.Length} open bay(s)");
    }

    private sealed class FloatNear : IEqualityComparer<float>
    {
        public bool Equals(float a, float b) => Mathf.Abs(a - b) < 0.01f;
        public int GetHashCode(float v) => 0;
    }

    // ------------------------------------------------------ the support limit

    /// <summary>
    /// The derived limit (BridgeSupport): nine pier courses. With the bed 2.5 m lower the inner piers
    /// stand nine courses, each on the one under it to a foot sunk under the ground, and the kit fits; at 3 m lower they would
    /// need ten, and the stone kit does not fit: the crossing draws a railed kit, whatever the seed.
    /// </summary>
    [Fact]
    public void PiersStackToTheGroundAndPastTheSupportLimitTheKitDoesNotFit()
    {
        Assert.Equal(9, BridgeSupport.StoneMaxPierCourses());
        // A top course block half on a crown over a 6 m opening, and a floor between the two crowns, keep more of the arch
        // than the railing over a crown does.
        Assert.True(BridgeSupportEstimates.StoneOnCrownFactor > BridgeSupport.StoneOnArchFactor * BridgeSupport.StoneRailOnRailFactor);
        Assert.True(BridgeSupportEstimates.StoneFloorBetweenCrownsFactor > BridgeSupport.StoneOnArchFactor * BridgeSupport.StoneRailOnRailFactor);
        var (c, w) = Reference();
        w.Drop = 2.5f;
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        var plan = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current).Where(IsPierBlock).Select(Frame).ToList();
        foreach (float along in new[] { -3f, 3f })
        {
            var pier = plan.Where(p => Mathf.Abs(p.At.x - along) <= 1f).ToList();
            var heights = pier.Select(p => p.At.z).Distinct().OrderByDescending(z => z).ToList();
            Assert.Equal(9, heights.Count);
            Assert.Equal(36, pier.Count);
            Assert.Equal(Deck - 1.5f, heights[0], 3);
            float foot = heights[heights.Count - 1] - 0.5f;
            Assert.True(foot <= w.GetHeight(along, 0f) - StairSupport.Bury && foot + 1f > w.GetHeight(along, 0f) - StairSupport.Bury);
        }
        bool drawn = false;
        for (int seed = 1; seed <= 30 && !drawn; seed++) { w.Seed = seed; drawn = BridgeStructures.KitFor(c, w, TestRecord.Current) == BridgeStructures.Kit.Stone; }
        Assert.True(drawn, "the stone kit is never drawn where it fits");

        w.Drop = 3f;
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        for (int seed = 1; seed <= 60; seed++)
        {
            w.Seed = seed;
            Assert.NotEqual(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
        }
    }

    /// <summary>
    /// A stone bridge drawn on the mounds its road stores (BridgeStructures.StoneMounds: the bed 3 m lower, its inner piers
    /// past the support limit) is read before its road is stored on those mounds, as at its first build: on the ground as
    /// the road would be stored (RoadTerrainModifier.AsStored, its mound points in it) the stone kit fits, no further mounds
    /// are found, and the no-kit verdict before storing (BridgeStructures.BuiltInNoKit) is the kit choice's own
    /// (BridgeStructures.KitFor): one reader, with no exemption for the mounds.
    /// </summary>
    [Fact]
    public void AStoneBridgeOnItsRoadsMoundsIsReadOnThemBeforeItsRoadIsStored()
    {
        var (c, w) = Reference();
        w.Drop = 3f;
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        List<StructureGround.Mound> mounds = new();
        for (int seed = 1; seed <= 60 && mounds.Count == 0; seed++) { w.Seed = seed; mounds = BridgeStructures.StoneMounds(c, w, TestRecord.Current); }
        Assert.NotEmpty(mounds);
        var points = mounds.SelectMany(m => RoadSpatialGrid.PointsOf(m.Plan(), intoLocation: false)).ToList();
        using (RoadTerrainModifier.AsStored(points, new List<(RoadSpatialGrid.RoadPoint, float)>()))
        {
            Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
            Assert.Empty(BridgeStructures.StoneMounds(c, w, TestRecord.Current));
            Assert.Equal(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
            Assert.Equal(BridgeStructures.KitFor(c, w, TestRecord.Current) == null, BridgeStructures.BuiltInNoKit(c, w, TestRecord.Current));
        }
    }

    /// <summary>
    /// A stone pier's mound is held to the one earthwork limit (StructureGround.MayRaise, RoadNetworkGenerator.ShapedLimit, 8 m),
    /// as a viaduct's: with the bed 8 m lower the inner piers stand on mounds past 3 m, each the
    /// least that brings its pier to its most courses (BridgeSupport.StoneMaxPierCourses, the pier as tall as the kit
    /// allows); with the bed 11 m lower a mound would pass 8 m and none is made, whatever the seed.
    /// </summary>
    [Fact]
    public void AStonePierMoundIsHeldToTheOneEarthworkLimit()
    {
        var (c, w) = Reference();
        w.Drop = 8f;
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        List<StructureGround.Mound> mounds = new();
        for (int seed = 1; seed <= 60 && mounds.Count == 0; seed++) { w.Seed = seed; mounds = BridgeStructures.StoneMounds(c, w, TestRecord.Current); }
        Assert.NotEmpty(mounds);
        float most = mounds.SelectMany(m => m.Points.Select(p => m.Top - w.GetHeight(p.x, p.y))).Max();
        Assert.InRange(most, 3.01f, RoadRules.Ambient.ShapedLimit + 1e-3f);
        float pierTop = Deck - BridgeLayout.StoneFloorDepth - BridgeSupport.StoneMaxPierCourses() + StairSupport.Bury;
        Assert.Contains(mounds, m => Mathf.Abs(m.Top - pierTop) < 1e-3f);

        w.Drop = 11f;
        for (int seed = 1; seed <= 60; seed++) { w.Seed = seed; Assert.Empty(BridgeStructures.StoneMounds(c, w, TestRecord.Current)); }
    }

    /// <summary>
    /// A stone pier's mound is the one owner's (DvergrViaduct.Stand, every kit's pier raised to its deck less the tallest it
    /// may stand) on the ground the stone kit reads under its pier bay, and never a rock: with the bed 8 m lower each mound's
    /// top is the stand the owner gives its pier (the deck's underside, at most the kit's courses less the sunk foot), on
    /// earth alone; with the bed 11 m lower the owner refuses every mound (past the one earthwork limit) and, the stone kit
    /// laying no rock, none is made where a viaduct pier would try one.
    /// </summary>
    [Fact]
    public void AStonePiersMoundIsTheOnePierStandOwnersWithNoRock()
    {
        var (c, w) = Reference();
        float top = Deck - BridgeLayout.StoneFloorDepth, most = BridgeSupport.StoneMaxPierCourses() - StairSupport.Bury;
        w.Drop = 8f;
        List<StructureGround.Mound> mounds = new();
        for (int seed = 1; seed <= 60 && mounds.Count == 0; seed++) { w.Seed = seed; mounds = BridgeStructures.StoneMounds(c, w, TestRecord.Current); }
        Assert.NotEmpty(mounds);
        var ground = StructureGround.At(w, TestRecord.Current);
        foreach (var m in mounds)
        {
            float low = m.Points.Min(p => ground(p));
            var stand = DvergrViaduct.Stand(low, top, most, earth: true, TestRecord.Current);
            Assert.True(stand.HasValue);
            Assert.Equal(m.Top, stand!.Value.Mound, 4);
            Assert.Equal(0f, stand.Value.Rock);
        }
        w.Drop = 11f;
        for (int seed = 1; seed <= 60; seed++)
        {
            w.Seed = seed;
            Assert.Empty(BridgeStructures.StoneMounds(c, w, TestRecord.Current));
        }
        Assert.Null(DvergrViaduct.Stand(top - most - RoadRules.Ambient.ShapedLimit - 1f, top, most, earth: true, TestRecord.Current));
    }

    /// <summary>
    /// A bridge is built in the kit its plan was solved in: the pieces carry it, and the first build saves it, though the
    /// ground has changed since so that the kits that fit (and the pick among them) would now give another.
    /// </summary>
    [Fact]
    public void TheKitSavedAtTheFirstBuildIsTheOneThePiecesWereSolvedIn()
    {
        var (c, w) = Reference();
        w.Drop = 2.5f;
        BridgeStructures.DecideKind(c, w, TestRecord.Current);
        for (w.Seed = 1; BridgeStructures.KitFor(c, w, TestRecord.Current) != BridgeStructures.Kit.Stone; w.Seed++) Assert.True(w.Seed < 60);
        List<StructurePiece> pieces = BridgeStructures.Solve(c, w, w.Seed, TestRecord.Current);
        Assert.All(pieces, p => Assert.Equal(BridgeStructures.Kit.Stone, p.Kit));
        Assert.All(pieces, p => Assert.Same(c, p.Crossing));
        w.Drop = 3f;
        Assert.NotEqual(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.True(BridgeStructures.ChooseKits(pieces, w, new[] { c }, TestRecord.Current));
        Assert.Equal(BridgeStructures.Kit.Stone, c.Kit);
    }

    /// <summary>
    /// A stone bridge chosen where it fitted never stacks a pier past the support limit when the ground under it is lowered
    /// later (a road cut under a pier): the courses past the limit, at the pier's foot, are left out.
    /// </summary>
    [Fact]
    public void AStoneBridgeKeepsItsPiersWithinTheSupportLimitWhenTheGroundIsLoweredLater()
    {
        var (c, w) = Reference();
        c.Kit = BridgeStructures.Kit.Stone;
        w.Drop = 6f;
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        foreach (bool complete in new[] { true, false })
        {
            var plan = (complete ? BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current) : BridgeLayout.SolveStone(c, w, 1, TestRecord.Current)).Where(IsPierBlock).Select(Frame).ToList();
            foreach (float along in new[] { -3f, 3f })
            {
                var heights = plan.Where(p => Mathf.Abs(p.At.x - along) <= 1f).Select(p => p.At.z).Distinct().ToList();
                Assert.NotEmpty(heights);
                Assert.True(heights.Count <= BridgeSupport.StoneMaxPierCourses(), $"{heights.Count} courses");
                if (complete) Assert.Equal(BridgeSupport.StoneMaxPierCourses(), heights.Count);
            }
        }
    }

    // ------------------------------------------------------------- the ends

    /// <summary>
    /// The taller ends met by the road: the near end level, the far end landed on its second row. The near end lays nothing
    /// past the deck: no step, footing or railing, the top course stopping a metre short of the end over the railing's
    /// last block. The far end's two steps are its deck flight's: the kit lays nothing past the deck there either.
    /// </summary>
    [Fact]
    public void AnEndMetLevelLaysNoStairsAndOneLandedOnARowLaysThatMany()
    {
        var (c, w) = Reference();
        w.Bank = TallBank;
        MetEnds.Set(c, w, fromLevel: true, toRow: 2);
        var (near, far) = BridgeStructures.Ends(c, w, TestRecord.Current);
        Assert.Equal((0, 2), (near.Steps, far.Steps));
        var plan = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current).Select(Frame).ToList();
        Assert.DoesNotContain(plan, p => p.At.x < -9.51f);
        Assert.DoesNotContain(plan, p => p.Prefab != BridgeLayout.StonePierBlock && p.Prefab != BridgeLayout.StoneFloorPrefab && p.At.x < -8.99f
            && p.At.z > Deck - 1f);
        foreach (float across in new[] { -2f, 2f })
        {
            Assert.Contains(plan, p => p.Prefab == BridgeLayout.StonePierBlock && Vector3.Distance(p.At, new Vector3(-9f, across, Deck - 0.5f)) < 0.02f);
            Assert.Contains(plan, p => p.Prefab == BridgeLayout.StonePierBlock && Vector3.Distance(p.At, new Vector3(-8f, across, Deck + 0.5f)) < 0.02f);
        }
        // The far end's two steps are the deck flight's, not the kit's: the kit lays nothing past the deck there either
        // (no stone stair, nothing past x = 10).
        Assert.DoesNotContain(plan, p => p.Prefab == BridgeLayout.StoneStairPrefab);
        Assert.DoesNotContain(plan, p => p.At.x > 10.5f);
        Assert.Equal(14f, far.Meet.x, 3);
    }

    // ------------------------------------------------------------------ ruin

    /// <summary>The bay (0 from the near end) a piece of a valley bridge (<see cref="Valley"/>) stands in, by its centre.</summary>
    private static int BayOf(ValleyWorld w, StructurePiece p) => Mathf.FloorToInt((p.Position.x + w.Half) / BridgeLayout.DeckSpan);
    /// <summary>The joint between bays (0 at the near end) a floor or a top course block is centred on.</summary>
    private static int JointOf(ValleyWorld w, StructurePiece p) => Mathf.RoundToInt((p.Position.x + w.Half) / BridgeLayout.DeckSpan);

    private static bool IsFloor(StructurePiece p) => Standing(p) && p.Prefab == BridgeLayout.StoneFloorPrefab;
    /// <summary>The railing's course beside the deck (a block or an arch a bay, level with the deck) and its top course, on
    /// the deck (not the railing beside the steps).</summary>
    private static bool IsRailing(ValleyWorld w, StructurePiece p) =>
        Standing(p) && Mathf.Abs(Mathf.Abs(p.Position.z) - BridgeLayout.DeckHalfWidth) < 0.01f && p.Position.y > Deck - 1f
        && Mathf.Abs(p.Position.x) <= w.Half + 0.01f;
    private static bool IsEdgeCourse(ValleyWorld w, StructurePiece p) => IsRailing(w, p) && p.Position.y < Deck;
    private static bool IsTopCourse(ValleyWorld w, StructurePiece p) => IsRailing(w, p) && p.Position.y > Deck;

    /// <summary>
    /// The ruin: fixed by the seed and the crossing; every piece standing is the complete bridge's, worn as a vanilla
    /// location's (<see cref="BridgeLayout.LocationDamageMin"/> to <see cref="BridgeLayout.LocationDamageMax"/>, as the
    /// Dvergr viaduct's); the piers, the steps, their footing and the railing beside them always stand, and so do the floors
    /// and railing over the bank bays; most seeds lose some railing.
    /// </summary>
    [Fact]
    public void TheRuinIsFixedWornAndThePiersStepsAndBankBaysStand()
    {
        var w = new ValleyWorld { Half = 24f };
        var c = Valley(w);
        int bays = BridgeLayout.Bays(c.Width);
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        var keys = new HashSet<string>(complete.Select(Key));
        bool Kept(StructurePiece p) => IsPierBlock(p) || p.Prefab is BridgeLayout.StoneStairPrefab or BridgeLayout.StonePillarPrefab
            || (p.Prefab == BridgeLayout.StonePierBlock && Mathf.Abs(p.Position.x) > w.Half)
            || (IsFloor(p) && (BayOf(w, p) == 0 || BayOf(w, p) == bays - 1))
            || (IsEdgeCourse(w, p) && (BayOf(w, p) == 0 || BayOf(w, p) == bays - 1));
        Assert.Equal(0, complete.Count(IsStrip));
        Assert.Equal(4, complete.Count(p => IsFloor(p) && (BayOf(w, p) == 0 || BayOf(w, p) == bays - 1)));
        int lostRailing = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
            Assert.Equal(ruined.Select(Key), BridgeLayout.SolveStone(c, w, seed, TestRecord.Current).Select(Key));
            Assert.Equal(ruined.Select(p => p.HealthFraction), BridgeLayout.SolveStone(c, w, seed, TestRecord.Current).Select(p => p.HealthFraction));
            foreach (StructurePiece p in ruined)
            {
                if (Standing(p)) Assert.Contains(Key(p), keys);
                Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax);
            }
            Assert.Equal(complete.Count(Kept), ruined.Count(Kept));
            if (ruined.Count(p => IsRailing(w, p)) < complete.Count(p => IsRailing(w, p))) lostRailing++;
        }
        Assert.True(lostRailing >= 15, $"only {lostRailing} of 20 seeds lost any railing");
    }

    /// <summary>
    /// The stone kit ruins at every kit's shares of the base curve's losses
    /// (<see cref="BridgeLayout.BridgeRuin"/>): over a 76 m deck (four 6 m openings among eleven) and 300 seeds, the floors
    /// lost at the deck share (and the open bays'), the arches under the deck at the support share, the railing at the course
    /// share (and more, for the pieces that go with a neighbour), and bays open from side to side, both their floors, at the
    /// hole share; a floor over a bank bay never lost, and never two bays running open.
    /// </summary>
    [Fact]
    public void TheStoneKitRuinsAtTheSharedProfileWithOnlyJumpableGaps()
    {
        BridgeLayout.RuinProfile shares = BridgeLayout.BridgeRuin;
        var w = new ValleyWorld { Half = 38f };
        var c = Valley(w);
        int bays = BridgeLayout.Bays(c.Width);
        var layout = BridgeLayout.StoneBays(bays)!;
        Assert.Equal(4, layout.Count(b => b == BridgeLayout.StoneBay.Open));
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        float Survives(float at, float share) =>
            BridgeLayout.RuinProfile.Survives(BridgeLayout.SpanSurvival(1f - Mathf.Abs(at - bays * 0.5f) / (bays * 0.5f)), share);

        // Expected losses per seed, from the shares alone.
        float expectFloors = 0f, expectArches = 0f, expectEdges = 0f, expectTops = 0f, expectHoles = 0f, expectBothLost = 0f;
        for (int j = 1; j <= bays - 2; j++)
        {
            float open = 1f - Survives(j + 0.5f, shares.HoleShare);
            expectHoles += open;
            expectFloors += 2f * (1f - Survives(j + 0.5f, shares.DeckShare) * (1f - open));
            // A bay whose two floors the deck's rolls both took is open from side to side too.
            float lost = 1f - Survives(j + 0.5f, shares.DeckShare);
            expectBothLost += lost * lost * (1f - open);
        }
        for (int i = 2; i <= bays - 2; i++) expectTops += 2f * (1f - Survives(i, shares.CourseShare));
        for (int j = 0; j < bays; j++)
        {
            if (layout[j] is BridgeLayout.StoneBay.ArchNear or BridgeLayout.StoneBay.ArchFar) expectArches += 4f * (1f - Survives(j + 0.5f, shares.SupportShare));
            if (j > 0 && j < bays - 1 && layout[j] != BridgeLayout.StoneBay.Open) expectEdges += 2f * (1f - Survives(j + 0.5f, shares.CourseShare));
        }

        int floors = complete.Count(IsFloor), arches = complete.Count(IsUnderArch);
        int edges = complete.Count(p => IsEdgeCourse(w, p)), tops = complete.Count(p => IsTopCourse(w, p));
        Assert.Equal(2 * bays, floors);
        int lostFloors = 0, lostArches = 0, lostEdges = 0, lostTops = 0, holes = 0;
        const int Seeds = 80;
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ruined = Ruined(c, w, seed);
            lostFloors += floors - ruined.Count(IsFloor);
            lostArches += arches - ruined.Count(IsUnderArch);
            lostEdges += edges - ruined.Count(p => IsEdgeCourse(w, p));
            lostTops += tops - ruined.Count(p => IsTopCourse(w, p));
            var floored = new int[bays];
            foreach (StructurePiece p in ruined)
                if (IsFloor(p)) floored[BayOf(w, p)]++;
            for (int j = 0; j < bays; j++)
            {
                if (floored[j] > 0) continue;
                Assert.True(j > 0 && j < bays - 1, $"seed {seed}: a floor over a bank bay lost");
                Assert.True(floored[j - 1] > 0, $"seed {seed}: bays {j - 1} and {j} both open from side to side: not a gap a player jumps");
                holes++;
            }
        }
        void Rate(string what, int lost, float expected, float low, float high)
        {
            float rate = lost / (float)Seeds;
            Assert.True(rate >= expected * low && rate <= expected * high,
                FormattableString.Invariant($"{what}: {rate:F2} lost a seed, expected {expected:F2} ({low}-{high} of it)"));
        }
        Rate("floors", lostFloors, expectFloors, 0.85f, 1.15f);
        Rate("arches", lostArches, expectArches, 0.9f, 1.1f);
        Rate("open bays", holes, expectHoles + expectBothLost, 0.75f, 1.25f);
        // On average over the deck, about the viaduct's: floors 6 % (with the open bays, 7 %), arches 32 %, the railing its
        // course's 17 % (TheRailingIsLostAtTheCourseShare).
        Assert.InRange(lostFloors / (float)(Seeds * floors), 0.05f, 0.09f);
        Assert.InRange(lostArches / (float)(Seeds * arches), 0.27f, 0.36f);
    }

    /// <summary>
    /// The railing is lost at the profile's course share, no more: a piece the rolls left with no neighbour (or a top block
    /// with nothing under it) has a neighbour put back, not dropped. Both courses, over an ordinary 60 m deck and over a 76 m
    /// one with four 6 m openings, against the share at each piece's place.
    /// </summary>
    [Theory]
    [InlineData(34f, 0)]
    [InlineData(38f, 4)]
    public void TheRailingIsLostAtTheCourseShare(float half, int openBays)
    {
        BridgeLayout.RuinProfile shares = BridgeLayout.BridgeRuin;
        var w = new ValleyWorld { Half = half };
        var c = Valley(w);
        int bays = BridgeLayout.Bays(c.Width);
        var layout = BridgeLayout.StoneBays(bays)!;
        Assert.Equal(openBays, layout.Count(b => b == BridgeLayout.StoneBay.Open));
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        float Survives(float at, float share) =>
            BridgeLayout.RuinProfile.Survives(BridgeLayout.SpanSurvival(1f - Mathf.Abs(at - bays * 0.5f) / (bays * 0.5f)), share);
        float expectEdges = 0f, expectTops = 0f;
        for (int i = 2; i <= bays - 2; i++) expectTops += 2f * (1f - Survives(i, shares.CourseShare));
        for (int j = 1; j < bays - 1; j++)
            if (layout[j] != BridgeLayout.StoneBay.Open) expectEdges += 2f * (1f - Survives(j + 0.5f, shares.CourseShare));
        int edges = complete.Count(p => IsEdgeCourse(w, p)), tops = complete.Count(p => IsTopCourse(w, p));
        int lostEdges = 0, lostTops = 0;
        const int Seeds = 80;
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ruined = Ruined(c, w, seed);
            lostEdges += edges - ruined.Count(p => IsEdgeCourse(w, p));
            lostTops += tops - ruined.Count(p => IsTopCourse(w, p));
        }
        float edgeRate = lostEdges / (float)Seeds, topRate = lostTops / (float)Seeds;
        Assert.True(edgeRate >= expectEdges * 0.85f && edgeRate <= expectEdges * 1.15f,
            FormattableString.Invariant($"edge course: {edgeRate:F2} lost a seed, expected {expectEdges:F2}"));
        Assert.True(topRate >= expectTops * 0.85f && topRate <= expectTops * 1.15f,
            FormattableString.Invariant($"top course: {topRate:F2} lost a seed, expected {expectTops:F2}"));
        Assert.InRange((lostEdges + lostTops) / (float)(Seeds * (edges + tops)), 0.15f, 0.19f);
    }

    /// <summary>
    /// A floor rests on a pier under it, on an arch of its lane under it, or between the two floors of its lane either side
    /// (stone held between two neighbours keeps their support less its vertical loss, WearNTear.UpdateSupport); over a 6 m
    /// opening's open bay it rests on each side on a crown of its lane or a floor. Where the ruin would leave one on none of
    /// them, an arch under it stands. Found over many seeds and checked floor by floor, against the rolls that would have
    /// taken every arch under it.
    /// </summary>
    [Fact]
    public void AFloorOnNothingKeepsAnArchUnderIt()
    {
        var w = new ValleyWorld { Half = 38f };
        var c = Valley(w);
        int bays = BridgeLayout.Bays(c.Width);
        var layout = BridgeLayout.StoneBays(bays)!;
        Assert.Contains(BridgeLayout.StoneBay.Open, layout);
        bool Rolled(BridgeLayout.Ruin r, int bay, int k) => r.Roll(bay, k, BridgeLayout.RoleStoneArch) >=
            BridgeLayout.RuinProfile.Survives(BridgeLayout.SpanSurvival(1f - Mathf.Abs(bay + 0.5f - bays * 0.5f) / (bays * 0.5f)),
                BridgeLayout.BridgeRuin.SupportShare);
        int found = 0, foundOpen = 0;
        for (int seed = 1; seed <= 3000 && (found < 3 || foundOpen < 1); seed++)
        {
            var ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
            var floor = new bool[bays, 2];
            var arch = new bool[bays, 4];
            foreach (StructurePiece p in ruined)
            {
                if (IsFloor(p)) floor[BayOf(w, p), p.Position.z < 0f ? 0 : 1] = true;
                else if (IsUnderArch(p)) arch[BayOf(w, p), Mathf.RoundToInt(p.Position.z + 1.5f)] = true;
            }
            var r = new BridgeLayout.Ruin(seed, c);
            for (int j = 1; j < bays - 1; j++)
                for (int l = 0; l < 2; l++)
                {
                    if (!floor[j, l] || layout[j] == BridgeLayout.StoneBay.Pier) continue;
                    if (layout[j] == BridgeLayout.StoneBay.Open)
                    {
                        foreach (int side in new[] { j - 1, j + 1 })
                        {
                            if (floor[side, l]) continue;
                            Assert.True(arch[side, 2 * l] || arch[side, 2 * l + 1], $"seed {seed}: the floor on open bay {j} has nothing on its side {side}");
                            if (Rolled(r, side, 2 * l) && Rolled(r, side, 2 * l + 1)) foundOpen++;
                        }
                        continue;
                    }
                    if (floor[j - 1, l] && floor[j + 1, l]) continue;
                    Assert.True(arch[j, 2 * l] || arch[j, 2 * l + 1], $"seed {seed}: the floor on bay {j} rests on nothing");
                    if (Rolled(r, j, 2 * l) && Rolled(r, j, 2 * l + 1)) found++;
                }
        }
        Assert.True(found >= 1, "no seed rolled every arch under a floor away");
        Assert.True(foundOpen >= 1, "no seed rolled every arch beside an open bay's floor away");
    }

    // ------------------------------------------------------------ kit choice

    /// <summary>
    /// From the Black Forest on (every biome but the Meadows and the Mistlands) a crossing the stone kit fits draws it, WoodRail
    /// or WoodBraced at even odds by the seed, every visit the same; a Meadows crossing never draws it, a Mistlands one is
    /// Dvergr wood. A crossing it does not fit draws the railed kits as the two-kit pick always did.
    /// <para>The odds are counted over 240 seeds in the Black Forest, each kit within 30 % of a third (about 3.3 standard
    /// deviations of an even draw). The draw reads the biome only through the kits that fit (<see cref="BridgeStructures.KitsThatFit"/>),
    /// so each other biome from the Black Forest on fits the same three kits and draws the Black Forest's kit seed by seed over
    /// the first 60 seeds (each kit about 20 times), and the Meadows fits only the railed kits: each of the 1680 draws the
    /// six other biomes' counts took, each a support reading, was the Black Forest's again.</para>
    /// </summary>
    [Fact]
    public void FromTheBlackForestOnTheStoneKitIsDrawnAtEvenOddsWithTheRailedKits()
    {
        var (c, w) = Reference();
        const int n = 120, perBiome = 12;
        w.Biome = Heightmap.Biome.BlackForest;
        var three = new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced, BridgeStructures.Kit.Stone };
        Assert.Equal(three.OrderBy(k => k), BridgeStructures.KitsThatFit(c, w, TestRecord.Current).OrderBy(k => k));
        var drawn = new BridgeStructures.Kit[n];
        var count = new Dictionary<BridgeStructures.Kit, int>();
        for (int i = 0; i < n; i++)
        {
            w.Seed = 1000 + i;
            BridgeStructures.Kit k = BridgeStructures.KitFor(c, w, TestRecord.Current)!.Value;
            Assert.Equal(k, BridgeStructures.KitFor(c, w, TestRecord.Current));
            drawn[i] = k;
            count[k] = count.TryGetValue(k, out int v) ? v + 1 : 1;
        }
        foreach (var kit in three)
            Assert.InRange(count.TryGetValue(kit, out int m) ? m : 0, n / 3 * 0.7f, n / 3 * 1.3f);
        Assert.Equal(n, count.Values.Sum());
        Assert.Equal(three.OrderBy(k => k), drawn.Take(perBiome).Distinct().OrderBy(k => k));
        foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains,
            Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean })
        {
            w.Biome = b;
            w.Seed = 1000;
            Assert.Equal(three.OrderBy(k => k), BridgeStructures.KitsThatFit(c, w, TestRecord.Current).OrderBy(k => k));
            for (int i = 0; i < perBiome; i++)
            {
                w.Seed = 1000 + i;
                Assert.True(drawn[i] == BridgeStructures.KitFor(c, w, TestRecord.Current), $"{b}, seed {w.Seed}: not the Black Forest's {drawn[i]}");
            }
        }
        w.Biome = Heightmap.Biome.Meadows;
        w.Seed = 1000;
        Assert.Equal(new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced }.OrderBy(k => k), BridgeStructures.KitsThatFit(c, w, TestRecord.Current).OrderBy(k => k));
        for (int i = 0; i < perBiome; i++)
        {
            w.Seed = 1000 + i;
            Assert.Contains(BridgeStructures.KitFor(c, w, TestRecord.Current), new BridgeStructures.Kit?[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced });
        }
        w.Biome = Heightmap.Biome.Mistlands;
        Assert.Equal(BridgeStructures.Kit.DvergrWood, BridgeStructures.KitFor(c, w, TestRecord.Current));

        // A 10 m deck takes one 6 m opening; a 6 m deck no stone bays: the railed kits, by the same roll as the two-kit pick.
        w.Biome = Heightmap.Biome.Plains;
        var ten = RoadCrossing.Between(new Vector2(-5f, 0f), new Vector2(5f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        ten.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        Assert.True(BridgeLayout.StoneFits(ten, w, TestRecord.Current));
        var short6 = RoadCrossing.Between(new Vector2(-3f, 0f), new Vector2(3f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        short6.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        Assert.False(BridgeLayout.StoneFits(short6, w, TestRecord.Current));
        for (int i = 0; i < n; i++)
        {
            w.Seed = 1000 + i;
            var expected = new BridgeLayout.Ruin(w.Seed, short6).Roll(0, BridgeLayout.Ruin.Centre, BridgeLayout.RoleKit) < 0.5f
                ? BridgeStructures.Kit.WoodRail : BridgeStructures.Kit.WoodBraced;
            Assert.Equal(expected, BridgeStructures.KitFor(short6, w, TestRecord.Current));
        }
    }

    /// <summary>The kit drawn is the kit built: a stone crossing's plan is the ruined stone kit's.</summary>
    [Fact]
    public void BridgeStructuresBuildsTheStoneKitItChose()
    {
        var (c, w) = Reference();
        c.Kit = BridgeStructures.Kit.Stone;
        Assert.Equal(BridgeLayout.SolveStone(c, w, 7, TestRecord.Current).Select(Key), BridgeStructures.Solve(c, w, 7, TestRecord.Current).Select(Key));
        Assert.Equal(BridgeLayout.SolveStoneComplete(c, w, 7, TestRecord.Current).Select(Key), BridgeStructures.SolveComplete(c, w, 7, TestRecord.Current).Select(Key));
        Assert.Equal(BridgeLayout.DeckHalfWidth, BridgeStructures.DeckHalfWidth(c, w, TestRecord.Current));
    }

    // --------------------------------------------------------- the ship's way

    /// <summary>A river <paramref name="half"/> each side of the origin, its bed at 27 m, the water at 30 m, the banks at
    /// <paramref name="bank"/>, and a bridge over it from a metre past each bank.</summary>
    private (RoadCrossing c, ValleyWorld w) River(float half, float bank = 31f)
    {
        var w = new ValleyWorld { Half = half, Bed = 27f, Bank = bank, River = true };
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-half - 1f, 0f), new Vector2(half + 1f, 0f), 27f, new Vector2(0f, 0f), 30f, CrossingKind.Bridge);
        c.WaterLevel = 30f;
        return (c, w);
    }

    /// <summary>
    /// Over a river a stone deck opens whole openings, and the piers between them, but for the half arch springing from
    /// each pier either side, the deck and railing over it: the fewest whose span holds the ship's way, measured with the
    /// stone deck's own depth (<see cref="BridgeLayout.StoneDeckDepth"/>). Over a 34 m river (five openings, the middle one
    /// 6 m) that is the middle three, 18 m from the second pier's face to the fifth's, its half arches 2 m into it either
    /// side: each half arch's four arches under the deck, the deck over it a floor a lane ending at its crown, the railing's
    /// lower course to its crown and its top course a metre short; nothing between the crowns, complete or ruined;
    /// everything snapping. The crossing draws stone at even odds; the same valley without the river (a lake as deep) opens the same.
    /// </summary>
    [Fact]
    public void OverARiverTheStoneKitOpensBetweenTwoHalfArches()
    {
        var (c, w) = River(16f);
        int bays = BridgeLayout.Bays(c.Width);
        var layout = BridgeLayout.StoneBays(bays)!;
        BridgeLayout.ShipWay way = Assert.IsType<BridgeLayout.ShipWay>(BridgeLayout.StoneShipWay(c, w));
        Assert.True(way.DeckWidth > 0f);
        Assert.True(BridgeLayout.StoneNavigationBays(c, w, layout, out int first, out int count));
        Assert.Equal((4, 9), (first, count));
        Assert.Equal(BridgeLayout.StoneBay.ArchNear, layout[first]);
        Assert.Equal(BridgeLayout.StoneBay.ArchFar, layout[first + count - 1]);
        Assert.True(first * 2f <= way.Centre - way.PierWidth * 0.5f - BridgeLayout.FairwayClearance);
        Assert.True((first + count) * 2f >= way.Centre + way.PierWidth * 0.5f + BridgeLayout.FairwayClearance);
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));

        float deck = BridgeStructures.DeckHeight(c, w, TestRecord.Current);
        float Along(StructurePiece p) => p.Position.x + 17f;
        bool At(StructurePiece p, string prefab, float along, float y) =>
            p.Prefab == prefab && Mathf.Abs(Along(p) - along) < 0.01f && Mathf.Abs(p.Position.y - y) < 0.01f;
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        foreach (var plan in new[] { complete }.Concat(Enumerable.Range(1, 20).Select(s => BridgeLayout.SolveStone(c, w, s, TestRecord.Current))))
        {
            Assert.DoesNotContain(plan, p => Along(p) > 10.01f && Along(p) < 23.99f);
            Assert.True(BridgeLayout.InStoneNavigationGap(c, w, 17f) && !BridgeLayout.InStoneNavigationGap(c, w, 9.9f)
                && !BridgeLayout.InStoneNavigationGap(c, w, 24.1f));
        }
        // The half arches: four arches abreast under the deck in the bays beside the piers (along 9 and 25 m).
        foreach (float along in new[] { 9f, 25f }) Assert.Equal(4, complete.Count(p => At(p, BridgeLayout.StoneArchPrefab, along, deck - 1.5f)));
        // The deck over them: a floor a lane on each half arch's bay, ending at its crown; the piers' floors beside them.
        foreach (float along in new[] { 7f, 9f, 25f, 27f }) Assert.Equal(2, complete.Count(p => At(p, BridgeLayout.StoneFloorPrefab, along, deck - 0.5f)));
        Assert.DoesNotContain(complete, p => IsStrip(p, deck));
        // The railing over them: its lower course an arch over each half arch's bay to its crown, the top course on the
        // joints at the piers' faces (8 and 26 m), a metre short of the crowns, none at 10 or 24 m.
        bool Rail(StructurePiece p, string prefab, float y, float along) => At(p, prefab, along, y)
            && Mathf.Abs(Mathf.Abs(p.Position.z) - BridgeLayout.DeckHalfWidth) < 0.01f;
        foreach (float along in new[] { 9f, 25f }) Assert.Equal(2, complete.Count(p => Rail(p, BridgeLayout.StoneArchPrefab, deck - 0.5f, along)));
        foreach (float along in new[] { 8f, 26f }) Assert.Equal(2, complete.Count(p => Rail(p, BridgeLayout.StonePierBlock, deck + 0.5f, along)));
        foreach (float along in new[] { 10f, 24f }) Assert.Equal(0, complete.Count(p => Rail(p, BridgeLayout.StonePierBlock, deck + 0.5f, along)));
        AssertEverySnaps(complete, "river, complete");
        for (int seed = 1; seed <= 20; seed++) AssertEverySnaps(BridgeLayout.SolveStone(c, w, seed, TestRecord.Current), $"river, seed {seed}");
        int stone = 0;
        for (int seed = 1; seed <= 60; seed++)
        {
            w.Seed = seed;
            if (BridgeStructures.KitFor(c, w, TestRecord.Current) == BridgeStructures.Kit.Stone) stone++;
        }
        Assert.InRange(stone, 10, 35);
        // The same valley without the river: a lake 3 m deep, which a ship sails too. The same way and the same opening.
        RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = true };
        w.River = false;
        BridgeLayout.ShipWay lake = Assert.IsType<BridgeLayout.ShipWay>(BridgeLayout.StoneShipWay(c, w));
        Assert.Equal((way.Centre, way.DeckWidth, way.PierWidth), (lake.Centre, lake.DeckWidth, lake.PierWidth));
        Assert.True(BridgeLayout.StoneNavigationBays(c, w, layout, out int lakeFirst, out int lakeCount));
        Assert.Equal((4, 9), (lakeFirst, lakeCount));
    }

    /// <summary>
    /// The stone kit's opening over a ship's way is every kit's open bays (<see cref="BridgeLayout.OpenBays(BridgeLayout.ShipWay, IReadOnlyList{ValueTuple{float, float}}, float, Func{float, float, bool}?)"/>,
    /// the one owner of how a kit's grid covers the way) on its own unequal grid: its openings from pier face to pier face,
    /// nothing reaching past a face but the half arches the ship's pass reads (<see cref="BridgeLayout.StoneGapHoldsShip"/>).
    /// Over the 34 m river the middle three openings (bays 4-12), over the 30 m one all but the bank piers (bays 1-13, the
    /// half arches in the way otherwise). The same owner on an equal grid is the railed kits' and the Dvergr wood bridge's.
    /// </summary>
    [Theory]
    [InlineData(16f, 4, 9)]
    [InlineData(14f, 1, 13)]
    public void TheStoneKitsOpeningIsEveryKitsOpenBaysOnItsPierFaces(float half, int first, int count)
    {
        var (c, w) = River(half);
        var layout = BridgeLayout.StoneBays(BridgeLayout.Bays(c.Width))!;
        BridgeLayout.ShipWay way = BridgeLayout.StoneShipWay(c, w)!.Value;
        float clear = BridgeLayout.WoodDeckHeight(c, w) - c.WaterLevel;
        var bays = new List<(int from, int to)>();
        for (int j = 0; j < layout.Length; j++)
        {
            if (layout[j] == BridgeLayout.StoneBay.Pier) continue;
            int k = j;
            while (k + 1 < layout.Length && layout[k + 1] != BridgeLayout.StoneBay.Pier) k++;
            bays.Add((j, k));
            j = k;
        }
        var openings = bays.Select(b => (b.from * BridgeLayout.DeckSpan, (b.to + 1) * BridgeLayout.DeckSpan)).ToList();
        var (a, n) = BridgeLayout.OpenBays(way, openings, 0f, (from, to) => BridgeLayout.StoneGapHoldsShip(way, from, to, clear))!.Value;
        Assert.True(BridgeLayout.StoneNavigationBays(c, w, layout, out int stoneFirst, out int stoneCount));
        Assert.Equal((bays[a].from, bays[a + n - 1].to - bays[a].from + 1), (stoneFirst, stoneCount));
        Assert.Equal((first, count), (stoneFirst, stoneCount));
        // An equal grid through the same owner is the fixed-grid form's answer.
        var equal = Enumerable.Range(0, 8).Select(i => (i * 4f, (i + 1) * 4f)).ToList();
        Assert.Equal(BridgeLayout.OpenBays(way, equal, 0.2f) ?? (0, 8), BridgeLayout.OpenBays(way, 4f, 8, 0.2f));
    }

    /// <summary>A stone_arch's colliders in its own frame (ValheimRIP stone_arch): its tall end, its crown's slab, and the
    /// strut between them, turned 37.5 degrees about its local z; each a centre, a size, and a turn.</summary>
    private static readonly (Vector3 centre, Vector3 size, float turn)[] ArchColliders =
    {
        (new Vector3(0.81137f, 0f, 0f), new Vector3(0.37726f, 1f, 1f), 0f),
        (new Vector3(0f, 0.38549f, 0f), new Vector3(2f, 0.22901f, 1f), 0f),
        (new Vector3(0.571f, 0.054f, 0f), new Vector3(0.37726f, 0.77673f, 1f), 37.53f),
    };

    /// <summary>
    /// How far along the deck (world x here) a piece's solid reaches between heights <paramref name="bottom"/> and
    /// <paramref name="top"/>, sampled through its colliders: an arch's three, a floor's or a block's box. Null where none of
    /// it stands at those heights.
    /// </summary>
    private static (float min, float max)? Reach(StructurePiece p, float bottom, float top)
    {
        var boxes = p.Prefab switch
        {
            BridgeLayout.StoneArchPrefab => ArchColliders,
            BridgeLayout.StoneFloorPrefab => new[] { (Vector3.zero, new Vector3(2f, 1f, 2f), 0f) },
            BridgeLayout.StonePierBlock => new[] { (Vector3.zero, new Vector3(2f, 1f, 1f), 0f) },
            BridgeLayout.StonePillarPrefab => new[] { (Vector3.zero, new Vector3(1f, 2f, 1f), 0f) },
            _ => new[] { (Vector3.zero, new Vector3(2f, 1f, 2f), 0f) },
        };
        // Every sample below lies within this of the piece's position (a turn keeps a length): a piece wholly over or under
        // the heights has none in them, as sampling it would find.
        static float Length(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        float reach = boxes.Max(x => Length(x.Item1) + 0.5f * Length(x.Item2)) + 0.01f;
        if (p.Position.y + reach < bottom || p.Position.y - reach > top) return null;
        float min = float.MaxValue, max = float.MinValue;
        const int n = 24;
        foreach (var (centre, size, turn) in boxes)
            for (int a = 0; a <= n; a++)
                for (int b = 0; b <= n; b++)
                    for (int k = 0; k <= 2; k++)
                    {
                        var local = new Vector3((a / (float)n - 0.5f) * size.x, (b / (float)n - 0.5f) * size.y, (k / 2f - 0.5f) * size.z);
                        float t = turn * Mathf.Deg2Rad;
                        local = new Vector3(local.x * Mathf.Cos(t) - local.y * Mathf.Sin(t), local.x * Mathf.Sin(t) + local.y * Mathf.Cos(t), local.z) + centre;
                        Vector3 world = p.Position + BridgeLayout.Rotate(local, p.PitchDegrees, p.YawDegrees, p.RollDegrees);
                        if (world.y < bottom || world.y > top) continue;
                        min = Mathf.Min(min, world.x);
                        max = Mathf.Max(max, world.x);
                    }
        return min <= max ? (min, max) : null;
    }

    /// <summary>
    /// The ship's way through a stone opening clears at every height band of the ship (its hull to 4 m, the mast, the
    /// yard, the masthead), each with the passing margin and the clearance each side: measured on the laid pieces through
    /// their colliders (the half arches' from the prefab), complete and ruined, over rivers of many widths and decks at
    /// several heights over the water.
    /// </summary>
    [Fact]
    public void TheShipsWayThroughAStoneOpeningClearsAtEveryHeight()
    {
        int checkedBridges = 0;
        foreach (float half in new[] { 9f, 10f, 11f, 12f, 13f, 14f, 15f, 16f, 17f, 18f, 19f, 20f, 22f, 24f })
            foreach (float bank in new[] { 31f, 33f, 35f })
            {
                var (c, w) = River(half, bank);
                if (!BridgeLayout.StoneFits(c, w, TestRecord.Current)) continue;
                BridgeLayout.ShipWay way = BridgeLayout.StoneShipWay(c, w)!.Value;
                float centre = way.Centre - half - 1f;   // in world x
                foreach (var plan in new[] { BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current), BridgeLayout.SolveStone(c, w, 7, TestRecord.Current) })
                    foreach (Ships.Band band in Ships.RiverShip.Bands)
                    {
                        float clear = band.Width * 0.5f + Ships.PassingMargin + BridgeLayout.FairwayClearance;
                        foreach (StructurePiece p in plan)
                        {
                            if (Reach(p, c.WaterLevel + band.Bottom, c.WaterLevel + band.Top) is not (float min, float max)) continue;
                            Assert.False(max > centre - clear + 0.01f && min < centre + clear - 0.01f,
                                FormattableString.Invariant($"half {half} bank {bank}: {p.Prefab} at ({p.Position.x:F2}, {p.Position.y:F2}) reaches {min:F2}..{max:F2} into the {band.Bottom}-{band.Top} m band's way {centre - clear:F2}..{centre + clear:F2}"));
                        }
                    }
                checkedBridges++;
            }
        Assert.True(checkedBridges >= 30, $"only {checkedBridges} stone river bridges checked");
    }

    /// <summary>What would stand on a kit's end steps is judged standing on the end flights (BridgeLayout.HeldOnTheEndFlights):
    /// a block within a bay of an end that the support rule finds falling (nothing under it, no flight met)
    /// is left out; the same block out on the span is the kit's own verdict, never left out here (BridgeStructures.CheckSupport).</summary>
    [Fact]
    public void APieceOnTheEndStepsIsKeptOnlyWhereItHolds()
    {
        var (c, w) = River(14f);
        var (near, far) = BridgeStructures.Ends(c, w, TestRecord.Current);
        float deck = BridgeStructures.DeckHeight(c, w, TestRecord.Current);
        StructurePiece Block(Vector2 at) => new() { Kind = StructurePieceKind.Beam, Prefab = BridgeLayout.StonePierBlock, Position = new Vector3(at.x, deck + 6f, at.y) };
        StructurePiece atTheEnd = Block(near.Edge + near.Up * 1f), onTheSpan = Block((near.Edge + far.Edge) * 0.5f);
        Assert.Contains(ViaductSupport.Of(w, new List<StructurePiece> { atTheEnd }, TestRecord.Current), h => h.Falls && !h.ThroughUnread);
        var pieces = new List<StructurePiece> { atTheEnd, onTheSpan };
        BridgeLayout.HeldOnTheEndFlights(pieces, c, w, TestRecord.Current);
        Assert.Equal(new[] { onTheSpan }, pieces);
    }

    /// <summary>
    /// Where the half arches would stand in the ship's way, the opening is widened by whole openings until they do not: over a
    /// 30 m river (two 6 m openings either side of the middle pier, 14 m from pier face to pier face, which holds the hull's
    /// way between the piers) the half arches and the deck over them would leave 10 m at the hull's height, under its 11.8 m,
    /// so the kit opens the fewest more that hold it, the deck all but its bank piers: 26 m between the piers, 22 m between
    /// the crowns. A river too narrow for any opening with its half arches (an 18 m deck, its openings 14 m from end pier to
    /// end pier) takes another kit.
    /// </summary>
    [Fact]
    public void WhereTheHalfArchesWouldStandInTheWayMoreOpens()
    {
        var (c, w) = River(14f);
        var layout = BridgeLayout.StoneBays(BridgeLayout.Bays(c.Width))!;
        BridgeLayout.ShipWay way = BridgeLayout.StoneShipWay(c, w)!.Value;
        float deck = BridgeStructures.DeckHeight(c, w, TestRecord.Current) - c.WaterLevel;
        // Bays 4-10 (14 m, an opening, the middle pier, an opening) hold the way between the piers alone ...
        Assert.True(4 * 2f <= way.Centre - way.PierWidth * 0.5f - BridgeLayout.FairwayClearance
            && 11 * 2f >= way.Centre + way.PierWidth * 0.5f + BridgeLayout.FairwayClearance);
        // ... but not the hull past their half arches.
        Assert.False(BridgeLayout.StoneGapHoldsShip(way, 8f, 22f, deck));
        Assert.True(BridgeLayout.StoneNavigationBays(c, w, layout, out int first, out int count));
        Assert.Equal((1, 13), (first, count));
        Assert.True(BridgeLayout.StoneGapHoldsShip(way, first * 2f, (first + count) * 2f, deck));
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        // The railing's last top-course block each side at each end (13 m out) stands where the kit's end steps would be; it is
        // judged standing on the end flights (BridgeLayout.HeldOnTheEndFlights). The support
        // rule holds it with no end met (kept), but it rests on no snap point of the kit's own: left out of this snap check, and
        // reported.
        static bool EndBlock(StructurePiece p) => p.Prefab == BridgeLayout.StonePierBlock && Mathf.Abs(Mathf.Abs(p.Position.x) - 13f) < 0.01f;
        AssertEverySnaps(BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current).Where(p => !EndBlock(p)).ToList(), "widened, complete");
        for (int seed = 1; seed <= 20; seed++) AssertEverySnaps(BridgeLayout.SolveStone(c, w, seed, TestRecord.Current).Where(p => !EndBlock(p)).ToList(), $"widened, seed {seed}");

        var (narrow, nw) = River(8f);
        var narrowLayout = BridgeLayout.StoneBays(BridgeLayout.Bays(narrow.Width))!;
        Assert.False(BridgeLayout.StoneNavigationBays(narrow, nw, narrowLayout, out _, out _));
        Assert.False(BridgeLayout.StoneFits(narrow, nw, TestRecord.Current));
    }

    /// <summary>
    /// The ruin of an opening's half arches is the rest's, but the floors over each, which end the deck there, always stand
    /// on an arch of their lane: where the rolls took both, one is put back. Over 300 seeds the half arches lose some
    /// arches, and every such floor keeps one under it.
    /// </summary>
    [Fact]
    public void AFloorOnAHalfArchAlwaysStandsOnAnArch()
    {
        var (c, w) = River(16f);
        float deck = BridgeStructures.DeckHeight(c, w, TestRecord.Current);
        float Along(StructurePiece p) => p.Position.x + 17f;
        int lost = 0;
        for (int seed = 1; seed <= 300; seed++)
        {
            var ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
            foreach (float bay in new[] { 9f, 25f })
                foreach (float lane in new[] { -1f, 1f })
                {
                    Assert.Contains(ruined, p => IsFloor(p) && Mathf.Abs(p.Position.y - (deck - 0.5f)) < 0.01f && Mathf.Abs(Along(p) - bay) < 0.01f
                        && Mathf.Abs(p.Position.z - lane) < 0.01f);
                    int arches = ruined.Count(p => p.Prefab == BridgeLayout.StoneArchPrefab && Mathf.Abs(p.Position.y - (deck - 1.5f)) < 0.01f
                        && Mathf.Abs(Along(p) - bay) < 0.01f && Mathf.Abs(p.Position.z - lane) < 1f);
                    Assert.True(arches >= 1, $"seed {seed}: the floor at {bay} m, lane {lane}, rests on no arch");
                    lost += 2 - arches;
                }
        }
        Assert.True(lost > 100, $"the half arches lost only {lost} arches over 300 seeds");
    }

    /// <summary>
    /// A ship passing under a stone deck would need its piers out of a way no stone opening spans, so the kit does not fit:
    /// over the river with high banks the crossing draws a railed kit, whatever the seed. (Stone's support never lifts its
    /// deck that high: nine courses under a deck at least 0.5 m over the water leave its underside under a ship's mast.)
    /// A deck whose openings all together span less than the ship's way (a 14 m deck's two 4 m openings and the pier
    /// between them, 10 m from end pier to end pier) does not fit either.
    /// </summary>
    [Fact]
    public void TheStoneKitFitsNoRiverAShipPassesUnderOrNoOpeningSpans()
    {
        var w = new ValleyWorld { Half = 16f, Bed = 27f, Bank = 43f, River = true };
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-17f, 0f), new Vector2(17f, 0f), 27f, new Vector2(0f, 0f), 30f, CrossingKind.Bridge);
        c.WaterLevel = 30f;
        BridgeLayout.ShipWay way = Assert.IsType<BridgeLayout.ShipWay>(BridgeLayout.StoneShipWay(c, w));
        Assert.Equal(0f, way.DeckWidth);
        Assert.False(BridgeLayout.StoneNavigationBays(c, w, BridgeLayout.StoneBays(BridgeLayout.Bays(c.Width))!, out _, out _));
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        for (int seed = 1; seed <= 60; seed++)
        {
            w.Seed = seed;
            Assert.NotEqual(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
        }
        // The highest a stone deck's underside stands over a river: its piers' courses on the bed, the water over the bed as
        // shallow as a ship floats in.
        Assert.True(BridgeSupport.StoneMaxPierCourses() + BridgeLayout.StoneFloorDepth - BridgeLayout.StoneDeckDepth
            - RoadCrossingDetector.FairwayMinDepth < Ships.RiverShip.Top);

        var narrow = new ValleyWorld { Half = 7f, Bed = 27f, Bank = 31f, River = true };
        _scope.WithWorld(narrow);
        var n = RoadCrossing.Between(new Vector2(-7f, 0f), new Vector2(7f, 0f), 27f, new Vector2(0f, 0f), 30f, CrossingKind.Bridge);
        n.WaterLevel = 30f;
        Assert.NotNull(BridgeLayout.StoneShipWay(n, narrow));
        Assert.Equal(7, BridgeLayout.StoneBays(BridgeLayout.Bays(n.Width))!.Length);
        Assert.False(BridgeLayout.StoneFits(n, narrow, TestRecord.Current));
    }

    // ------------------------------------------------------------- fallen pieces

    /// <summary>A valley as <see cref="ValleyWorld"/>'s with its bed rising toward both banks and falling across the deck,
    /// so a fallen piece lies on a slope.</summary>
    private sealed class SlopedValleyWorld : WorldGenerator
    {
        public float Half = 38f, Bed = 28f, Bank = 33.7f, Rise = 2.5f, Across = 0.3f;
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) < Half ? Bed + Rise * Mathf.Abs(wx) / Half + Across * wy : Bank;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.BlackForest;
        public override int GetSeed() => 76;
    }

    private static bool IsFallen(StructurePiece p) => p.Kind == StructurePieceKind.Debris;

    /// <summary>A piece's eight corners, turned as it is laid (BridgeLayout.Rotate, Unity's Euler order).</summary>
    private static List<Vector3> Corners(StructurePiece p)
    {
        Assert.True(BuriedPieces.BoundsOf(p.Prefab, out Vector3 min, out Vector3 max), p.Prefab);
        var corners = new List<Vector3>();
        for (int k = 0; k < 8; k++)
            corners.Add(p.Position + BridgeLayout.Rotate(new Vector3((k & 1) == 0 ? min.x : max.x, (k & 2) == 0 ? min.y : max.y,
                (k & 4) == 0 ? min.z : max.z), p.PitchDegrees, p.YawDegrees, p.RollDegrees));
        return corners;
    }

    /// <summary>A fallen piece lies on the ground as a fallen block does: its lowest corner sunk a share of its height as it lies
    /// into the ground under that corner (BridgeLayout.FallenSinkLeast to FallenSinkMost), and tilted off level
    /// (BridgeLayout.FallenTiltLeast at least), never as the hammer lays a piece.</summary>
    private static void AssertLiesFallen(StructurePiece p, Func<Vector2, float> ground, string what)
    {
        List<Vector3> corners = Corners(p);
        Vector3 low = corners.OrderBy(q => q.y).First();
        float height = corners.Max(q => q.y) - low.y;
        float g = ground(new Vector2(low.x, low.z));
        Assert.InRange(low.y, g - BridgeLayout.FallenSinkMost * height - 1e-3f, g - BridgeLayout.FallenSinkLeast * height + 1e-3f);
        float up = BridgeLayout.Rotate(Vector3.up, p.PitchDegrees, p.YawDegrees, p.RollDegrees).y;
        Assert.True(up <= Mathf.Cos(BridgeLayout.FallenTiltLeast * Mathf.Deg2Rad) + 1e-4f,
            $"{what}: {p.Prefab} at {p.Position} lies {(float)Math.Acos(Mathf.Clamp(up, -1f, 1f)) * Mathf.Rad2Deg:F1} deg off level");
    }

    /// <summary>
    /// A stone bridge's ruin: of the floors and railing it leaves out, some lie fallen on the ground under it
    /// (BridgeLayout.EmitFallen), each the prefab of a piece left out, on the deck's inner length (off the banks' bays and their
    /// steps), under the deck, out of every pier that stands and out of the opening over a river, lying as a fallen block does on
    /// the ground under it, flat or sloped. The bridge itself is the ruin it was: no fallen piece is read as part of it.
    /// </summary>
    [Fact]
    public void AStoneRuinsFallenPiecesLieOnTheGroundUnderItOutOfItsPiersAndOpening()
    {
        var sites = new List<(string name, RoadCrossing c, WorldGenerator w)>();
        foreach (bool river in new[] { false, true })
        {
            var w = new ValleyWorld { Half = 38f, River = river };
            sites.Add((river ? "river" : "valley", Valley(w), w));
        }
        var sloped = new SlopedValleyWorld();
        _scope.WithWorld(sloped);
        var sc = RoadCrossing.Between(new Vector2(-sloped.Half, 0f), new Vector2(sloped.Half, 0f), sloped.Bed, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        sc.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        sites.Add(("sloped", sc, sloped));
        int fallen = 0, sideways = 0;
        foreach (var (name, c, w) in sites)
        {
            _scope.WithWorld(w);
            Func<Vector2, float> ground = StructureGround.At(w, TestRecord.Current);
            float deck = BridgeLayout.WoodDeckHeight(c, w);
            int bays = BridgeLayout.Bays(c.Width);
            float half = c.Width * 0.5f;
            float Along(Vector3 q) => q.x + half;
            var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
            var piers = complete.Where(IsPierBlock).Select(p => Mathf.FloorToInt(Along(p.Position) / BridgeLayout.DeckSpan)).Distinct().ToList();
            var decked = complete.Where(IsFloor).Select(p => Mathf.FloorToInt(Along(p.Position) / BridgeLayout.DeckSpan)).ToHashSet();
            var opened = Enumerable.Range(1, bays - 2).Where(j => !decked.Contains(j)).ToList();
            Assert.Equal(name == "river", opened.Count > 0);
            for (int seed = 1; seed <= 40; seed++)
            {
                var ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
                foreach (string prefab in new[] { BridgeLayout.StoneFloorPrefab, BridgeLayout.StonePierBlock, BridgeLayout.StoneArchPrefab })
                    Assert.True(ruined.Count(p => IsFallen(p) && p.Prefab == prefab)
                        <= complete.Count(p => p.Prefab == prefab) - ruined.Count(p => Standing(p) && p.Prefab == prefab),
                        $"{name} seed {seed}: more {prefab} fallen than the ruin left out");
                foreach (StructurePiece p in ruined.Where(IsFallen))
                {
                    fallen++;
                    string what = $"{name} seed {seed}";
                    Assert.Contains(p.Prefab, new[] { BridgeLayout.StoneFloorPrefab, BridgeLayout.StonePierBlock, BridgeLayout.StoneArchPrefab });
                    AssertLiesFallen(p, ground, what);
                    if (Mathf.Abs(p.Position.z) > BridgeLayout.DeckHalfWidth) sideways++;
                    foreach (Vector3 q in Corners(p).Append(p.Position))
                    {
                        // Under the deck's floors, never on its walk, and on its inner length: off the banks' bays and steps.
                        Assert.True(q.y <= deck - BridgeLayout.StoneFloorDepth + 1e-3f, $"{what}: {p.Prefab} at {p.Position} reaches {q.y:F2}, over the deck's underside");
                        Assert.InRange(Along(q), BridgeLayout.DeckSpan - 1e-3f, (bays - 1) * BridgeLayout.DeckSpan + 1e-3f);
                        // Out of every pier that stands, its 2 x 4 m.
                        int bay = Mathf.FloorToInt(Along(q) / BridgeLayout.DeckSpan);
                        Assert.False(piers.Any(j => Along(q) > j * BridgeLayout.DeckSpan + 0.01f && Along(q) < (j + 1) * BridgeLayout.DeckSpan - 0.01f)
                            && Mathf.Abs(q.z) < BridgeLayout.DeckHalfWidth - 0.01f, $"{what}: {p.Prefab} at {p.Position} is in a pier");
                        // Out of the opening over the river, and the fairway's clearance beside it.
                        if (opened.Count > 0)
                            Assert.False(Along(q) > opened.Min() * BridgeLayout.DeckSpan - BridgeLayout.FairwayClearance + 1e-3f
                                && Along(q) < (opened.Max() + 1) * BridgeLayout.DeckSpan + BridgeLayout.FairwayClearance - 1e-3f,
                                $"{what}: {p.Prefab} at {p.Position} is in the opening over the river");
                    }
                }
            }
        }
        Assert.True(fallen > 0, "no piece fell");
        Assert.True(sideways > 0, "no railing piece fell out past the deck's edge");
    }

    /// <summary>
    /// A low stone bridge's ruin, its deck a metre or so over the ground (flat, over a river, sloped): no room under its deck,
    /// yet some of the railing and parapet it leaves out lie fallen on the ground beside it (BridgeLayout.EmitFallen), tipped out
    /// past its side. Each lies as a fallen block does, on the deck's inner length (off the banks' bays and steps), out of every
    /// pier that stands and the opening over a river; where it reaches under the deck, under the arches' feet, under the
    /// railing's course, under its underside, and nowhere over the railing's top; a floor only where it fits under its place,
    /// never higher than the deck's underside.
    /// </summary>
    [Fact]
    public void ALowStoneRuinsFallenPiecesLieOnTheGroundBesideIt()
    {
        var sites = new List<(string name, RoadCrossing c, WorldGenerator w)>();
        foreach (var (name, over, river) in new[] { ("a metre", 1f, false), ("a metre and a half", 1.5f, false), ("a metre over a river", 1f, true) })
        {
            var w = new ValleyWorld { Half = 38f, Bed = Deck - over, River = river };
            sites.Add((name, Valley(w), w));
        }
        var sloped = new SlopedValleyWorld { Bed = Deck - 1.5f, Rise = 0.5f, Across = 0.2f };
        _scope.WithWorld(sloped);
        var sc = RoadCrossing.Between(new Vector2(-sloped.Half, 0f), new Vector2(sloped.Half, 0f), sloped.Bed, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        sc.WaterLevel = Deck - BridgeLayout.DeckFreeboard;
        sites.Add(("sloped", sc, sloped));
        Assert.True(BuriedPieces.BoundsOf(BridgeLayout.StonePierBlock, out _, out Vector3 block));
        float face = BridgeLayout.DeckHalfWidth + block.z;
        foreach (var (name, c, w) in sites)
        {
            _scope.WithWorld(w);
            Func<Vector2, float> ground = StructureGround.At(w, TestRecord.Current);
            float deck = BridgeLayout.WoodDeckHeight(c, w);
            Assert.InRange(deck - ground(new Vector2(0f, 0f)), 0.5f, 2f);
            int bays = BridgeLayout.Bays(c.Width);
            float half = c.Width * 0.5f;
            float Along(Vector3 q) => q.x + half;
            var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
            var piers = complete.Where(IsPierBlock).Select(p => Mathf.FloorToInt(Along(p.Position) / BridgeLayout.DeckSpan)).Distinct().ToList();
            var decked = complete.Where(IsFloor).Select(p => Mathf.FloorToInt(Along(p.Position) / BridgeLayout.DeckSpan)).ToHashSet();
            var opened = Enumerable.Range(1, bays - 2).Where(j => !decked.Contains(j)).ToList();
            int fallen = 0, beside = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                foreach (StructurePiece p in BridgeLayout.SolveStone(c, w, seed, TestRecord.Current).Where(IsFallen))
                {
                    fallen++;
                    string what = $"{name} seed {seed}: {p.Prefab} at {p.Position}";
                    Assert.Contains(p.Prefab, new[] { BridgeLayout.StoneFloorPrefab, BridgeLayout.StonePierBlock, BridgeLayout.StoneArchPrefab });
                    AssertLiesFallen(p, ground, what);
                    List<Vector3> corners = Corners(p);
                    // The nearest it reaches to the crossing's line (0 across it), and its top.
                    float nearest = corners.Min(q => q.z) > 0f ? corners.Min(q => q.z) : corners.Max(q => q.z) < 0f ? -corners.Max(q => q.z) : 0f;
                    float top = corners.Max(q => q.y);
                    if (nearest >= face) beside++;
                    if (nearest < BridgeLayout.DeckHalfWidth)
                        Assert.True(top <= deck - BridgeLayout.StoneDeckDepth + 1e-3f, $"{what} reaches {top:F2} under the deck, over the arches' feet");
                    else if (nearest < face)
                        Assert.True(top <= deck - BridgeLayout.StoneFloorDepth + 1e-3f, $"{what} reaches {top:F2} under the railing, over the deck's underside");
                    Assert.True(top <= deck + BridgeLayout.StoneRailOverDeck + 1e-3f, $"{what} reaches {top:F2}, over the railing's top");
                    if (p.Prefab == BridgeLayout.StoneFloorPrefab)
                        Assert.True(top <= deck - BridgeLayout.StoneFloorDepth + 1e-3f, $"{what}: a floor reaches {top:F2}, over the deck's underside");
                    foreach (Vector3 q in corners.Append(p.Position))
                    {
                        Assert.InRange(Along(q), BridgeLayout.DeckSpan - 1e-3f, (bays - 1) * BridgeLayout.DeckSpan + 1e-3f);
                        Assert.False(piers.Any(j => Along(q) > j * BridgeLayout.DeckSpan + 0.01f && Along(q) < (j + 1) * BridgeLayout.DeckSpan - 0.01f)
                            && Mathf.Abs(q.z) < BridgeLayout.DeckHalfWidth - 0.01f, $"{what} is in a pier");
                        if (opened.Count > 0)
                            Assert.False(Along(q) > opened.Min() * BridgeLayout.DeckSpan - BridgeLayout.FairwayClearance + 1e-3f
                                && Along(q) < (opened.Max() + 1) * BridgeLayout.DeckSpan + BridgeLayout.FairwayClearance - 1e-3f,
                                $"{what} is in the opening over the river");
                    }
                }
            }
            Assert.True(fallen > 0, $"{name}: no piece of a low bridge fell");
            Assert.True(beside > 0, $"{name}: no piece of a low bridge fell beside it");
        }
    }

    /// <summary>
    /// A stone bridge's fallen pieces are its ruin's: fixed by the seed and the crossing (the same twice, other seeds other
    /// ones), their health worn as every piece of the ruin's. Over a long span, some of the pieces left out fall
    /// (BridgeLayout.FallenChance), never none and never every one.
    /// </summary>
    [Fact]
    public void AStoneRuinsFallenPiecesAreSeededAndSomeOfThoseLeftOut()
    {
        var w = new ValleyWorld { Half = 38f };
        var c = Valley(w);
        var complete = BridgeLayout.SolveStoneComplete(c, w, 1, TestRecord.Current);
        bool Rolled(StructurePiece p) => IsFloor(p) || IsRailing(w, p);
        int lost = 0, fell = 0, seedsAllFell = 0;
        var signatures = new HashSet<string>();
        for (int seed = 1; seed <= 100; seed++)
        {
            var ruined = Ruined(c, w, seed);
            var all = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
            Assert.Equal(VineOwnerViaductTests.Sig(all), VineOwnerViaductTests.Sig(BridgeLayout.SolveStone(c, w, seed, TestRecord.Current)));
            var fallen = all.Where(IsFallen).ToList();
            Assert.All(fallen, p => Assert.InRange(p.HealthFraction, BridgeLayout.LocationDamageMin, BridgeLayout.LocationDamageMax));
            signatures.Add(VineOwnerViaductTests.Sig(fallen));
            int left = complete.Count(Rolled) - ruined.Count(Rolled);
            lost += left;
            fell += fallen.Count;
            if (left > 0 && fallen.Count == left) seedsAllFell++;
        }
        Assert.True(signatures.Count > 90, $"only {signatures.Count} ways the pieces fell in 100 seeds");
        float share = fell / (float)lost;
        Assert.InRange(share, 0.5f * BridgeLayout.FallenChance, BridgeLayout.FallenChance * 1.2f);
        Assert.True(seedsAllFell < 5, $"every piece left out fell in {seedsAllFell} seeds");
    }

    /// <summary>The wooden kits lay no fallen pieces: a wooden railed bridge's only debris is a fallen column's pole, and the
    /// Dvergr wood kit's none.</summary>
    [Fact]
    public void AWoodenRuinLaysNoFallenPieces()
    {
        var w = new ValleyWorld { Half = 38f };
        var c = Valley(w);
        foreach (var kit in new[] { BridgeLayout.Rail, BridgeLayout.Braced })
            for (int seed = 1; seed <= 40; seed++)
                Assert.All(BridgeLayout.SolveRailed(c, w, seed, kit, TestRecord.Current).Where(IsFallen), p => Assert.Equal(BridgeLayout.DebrisPrefab, p.Prefab));
        var mist = new ValleyWorld { Half = 38f, Biome = Heightmap.Biome.Mistlands };
        var m = Valley(mist);
        for (int seed = 1; seed <= 40; seed++)
            Assert.DoesNotContain(DvergrWoodBridge.Solve(m, mist, seed, TestRecord.Current), IsFallen);
    }

    /// <summary>
    /// A Dvergr viaduct's ruin: of the iron floors, black marble course, heads and arches it leaves out, some lie fallen on the
    /// ground under it (BridgeLayout.EmitFallen, the stone kit's rule), each a prefab the ruin left out, lying as a fallen block
    /// does, under its floors and out of its piers' footings.
    /// </summary>
    [Fact]
    public void AViaductsRuinsFallenPiecesLieOnTheGroundUnderIt()
    {
        var valley = new DvergrViaductTests.MistValley();
        _scope.WithWorld(valley);
        RoadCrossing v = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), valley, out _, TestRecord.Current)!;
        Func<Vector2, float> ground = StructureGround.At(valley, TestRecord.Current);
        var complete = DvergrViaduct.SolveComplete(v, valley, 1, TestRecord.Current);
        float floors = complete.Where(p => p.Prefab == DvergrViaduct.Floor && p.Kind == StructurePieceKind.ViaductDeck).Max(p => p.Position.y);
        var footings = complete.Where(p => p.Prefab == DvergrViaduct.Footing).Select(p => new Vector2(p.Position.x, p.Position.z)).ToList();
        Assert.NotEmpty(footings);
        var prefabs = new[] { DvergrViaduct.Floor, DvergrViaduct.Block, DvergrViaduct.Arch, DvergrViaduct.HeadLeft, DvergrViaduct.HeadRight };
        int fallen = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var ruined = DvergrViaduct.Solve(v, valley, seed, TestRecord.Current);
            foreach (StructurePiece p in ruined.Where(IsFallen))
            {
                fallen++;
                Assert.Contains(p.Prefab, prefabs);
                AssertLiesFallen(p, ground, $"viaduct seed {seed}");
                foreach (Vector3 q in Corners(p))
                {
                    Assert.True(q.y <= floors, $"seed {seed}: {p.Prefab} at {p.Position} reaches {q.y:F2}, over the floors' underside");
                    Assert.All(footings, f => Assert.True(Vector2.Distance(f, new Vector2(q.x, q.z)) > 0.5f, $"seed {seed}: {p.Prefab} at {p.Position} is in a pier"));
                }
            }
            foreach (string prefab in prefabs)
                Assert.True(ruined.Count(p => IsFallen(p) && p.Prefab == prefab)
                    <= complete.Count(p => p.Prefab == prefab) - ruined.Count(p => !IsFallen(p) && p.Prefab == prefab), $"seed {seed}: more {prefab} fallen than left out");
        }
        Assert.True(fallen > 0, "no piece of the viaduct fell");
    }

    /// <summary>
    /// A bridge's <paramref name="pieces"/> as it is planned (BridgeLayout.DebrisOutOfTheWay): no piece of its debris is in a walker's
    /// box (RockClearances.Near, the boxes the rock carve keeps open), nor in a Location's footprint
    /// (RoadLocationProtection.StructureEnters); only debris is moved or left out, every other piece as it was.
    /// </summary>
    private static List<StructurePiece> AssertDebrisOutOfTheWay(List<StructurePiece> pieces, WorldGenerator w, string what)
    {
        List<StructurePiece> laid = BridgeLayout.DebrisOutOfTheWay(pieces, w, RoadRules.OfNetwork, saved: false);
        Assert.Equal(pieces.Where(p => !IsFallen(p)), laid.Where(p => !IsFallen(p)));
        Func<Vector2, float> finished = StructureGround.At(w, RoadRules.OfNetwork);
        bool Ground(Vector3 at, out float h) { h = finished(new Vector2(at.x, at.z)); return !float.IsNaN(h); }
        foreach (StructurePiece p in laid.Where(IsFallen))
        {
            Assert.Null(RoadLocationProtection.StructureEnters(new[] { p }, Array.Empty<RoadLocationProtection.Targets>(), out _));
            List<Vector3> corners = Corners(p);
            foreach (RockClearance box in RockClearances.Near(p.Position, 8f, Ground, out _))
            {
                Quaternion back = Quaternion.Inverse(box.Turn);
                var local = corners.Select(q => back * (q - box.Centre)).ToList();
                bool apart = local.Max(q => q.x) <= -box.Half.x || local.Min(q => q.x) >= box.Half.x
                    || local.Max(q => q.y) <= -box.Half.y || local.Min(q => q.y) >= box.Half.y
                    || local.Max(q => q.z) <= -box.Half.z || local.Min(q => q.z) >= box.Half.z;
                Assert.True(apart, $"{what}: {p.Prefab} at {p.Position} is in the walker's box at {box.Centre}");
            }
        }
        return laid;
    }

    /// <summary>A road along z at <paramref name="x"/> under a crossing along x (RoadSpatialGrid), 4 m wide.</summary>
    private static void RoadUnder(float x, WorldGenerator w)
    {
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(x, -40f), new(x, 40f) }, 4f, w, RoadRules.Plain);
    }

    /// <summary>
    /// A road passing under a stone bridge and under a viaduct: their ruins' fallen pieces (and a fallen column's pole) may lie
    /// on the road and its verge, but never in the corridor the rock carve keeps open over it (RockClearances); one in it is
    /// moved out across the road to the corridor's nearer side, not left out, where there is room.
    /// </summary>
    [Fact]
    public void ARuinsDebrisLiesBesideTheCorridorOfARoadUnderItNeverInIt()
    {
        var w = new ValleyWorld { Half = 38f };
        RoadCrossing c = Valley(w);
        var valley = new DvergrViaductTests.MistValley();
        _scope.WithWorld(valley);
        RoadCrossing v = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), valley, out _, TestRecord.Current)!;
        var sites = new List<(string name, Func<int, List<StructurePiece>> solve, WorldGenerator w)>
        {
            ("stone", seed => BridgeLayout.SolveStone(c, w, seed, TestRecord.Current), w),
            ("viaduct", seed => DvergrViaduct.Solve(v, valley, seed, TestRecord.Current), valley),
        };
        foreach (var (name, solve, world) in sites)
        {
            _scope.WithWorld(world);
            int moved = 0, beside = 0;
            for (int seed = 1; seed <= 12; seed++)
            {
                List<StructurePiece> ruined = solve(seed);
                StructurePiece? first = ruined.FirstOrDefault(IsFallen);
                if (first == null) continue;
                float x = first.Position.x;
                RoadUnder(x, world);
                var was = ruined.Where(IsFallen).Select(p => p.Position).ToHashSet();
                foreach (StructurePiece p in AssertDebrisOutOfTheWay(ruined, world, $"{name} seed {seed}").Where(IsFallen))
                {
                    if (!was.Contains(p.Position)) moved++;
                    // On the road or its verge, 2 m past its 4 m.
                    if (Mathf.Abs(p.Position.x - x) < 4f) beside++;
                }
            }
            RoadSpatialGrid.Clear();
            Assert.True(moved > 0, $"{name}: no piece was moved out of the road's corridor");
            Assert.True(beside > 0, $"{name}: no piece lies on the road beside its corridor");
        }
    }

    /// <summary>A Location's footprint keeps a ruin's fallen pieces out (RoadLocationProtection.StructureEnters, every footprint
    /// kept whole): a piece in it is left out, the bridge and the debris outside it lie as they were.</summary>
    [Fact]
    public void ARuinsDebrisIsKeptOutOfALocationsFootprint()
    {
        var w = new ValleyWorld { Half = 38f };
        RoadCrossing c = Valley(w);
        int kept = 0, left = 0;
        try
        {
            for (int seed = 1; seed <= 12; seed++)
            {
                List<StructurePiece> ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
                StructurePiece? first = ruined.FirstOrDefault(IsFallen);
                if (first == null) continue;
                RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(first.Position.x, first.Position.z), 3f) });
                List<StructurePiece> laid = AssertDebrisOutOfTheWay(ruined, w, $"seed {seed}");
                Assert.DoesNotContain(first, laid);
                var was = ruined.Where(IsFallen).ToHashSet();
                foreach (StructurePiece p in laid.Where(IsFallen))
                {
                    Assert.Contains(p, was);
                    kept++;
                }
                left += was.Count - laid.Count(IsFallen);
            }
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
        Assert.True(left > 0, "no piece was left out of the footprint");
        Assert.True(kept > 0, "no piece outside the footprint was kept");
    }

    /// <summary>
    /// A saved bridge (BuiltBridges, laid as its first zone was built) with a road laid under it later: as it is planned again
    /// (BridgeStructures.PlannedPieces), debris in the road's corridor that an unsaved bridge would move out is left out, and no
    /// piece moves, so none is carried into another zone than the one it was saved in. Every other piece is as saved.
    /// </summary>
    [Fact]
    public void ASavedRuinsDebrisIsLeftOutOfACorridorNeverMoved()
    {
        var w = new ValleyWorld { Half = 38f };
        RoadCrossing c = Valley(w);
        _scope.WithWorld(w);
        int moved = 0;
        try
        {
            for (int seed = 1; seed <= 12; seed++)
            {
                BuiltBridges.Reset();
                RoadSpatialGrid.Clear();
                List<StructurePiece> ruined = BridgeLayout.SolveStone(c, w, seed, TestRecord.Current);
                StructurePiece? first = ruined.FirstOrDefault(IsFallen);
                if (first == null) continue;
                BuiltBridge built = Assert.IsType<BuiltBridge>(BuiltBridges.Keep(c, ruined, StructureGround.Vertices(w, RoadRules.OfNetwork)));
                List<StructurePiece> saved = built.PiecesFor(c);
                RoadUnder(first.Position.x, w);
                var savedKeys = saved.Select(StructureAppendQueue.Key).ToHashSet();
                var savedZones = saved.Select(p => ZoneSystem.GetZone(p.Position)).ToHashSet();
                // What an unsaved bridge's pieces would do: some moved out of the corridor.
                List<StructurePiece> unsaved = BridgeLayout.DebrisOutOfTheWay(saved, w, RoadRules.OfNetwork, saved: false);
                moved += unsaved.Count(p => IsFallen(p) && !savedKeys.Contains(StructureAppendQueue.Key(p)));

                List<StructurePiece> planned = BridgeStructures.PlannedPieces(c, w, seed, RoadRules.OfNetwork);
                string what = $"seed {seed}";
                Assert.All(planned, p => Assert.True(savedKeys.Contains(StructureAppendQueue.Key(p)), $"{what}: {p.Prefab} moved to {p.Position}"));
                Assert.All(planned, p => Assert.Contains(ZoneSystem.GetZone(p.Position), savedZones));
                Assert.Equal(saved.Where(p => !IsFallen(p)).Select(StructureAppendQueue.Key), planned.Where(p => !IsFallen(p)).Select(StructureAppendQueue.Key));
                // The debris left is the unsaved pass's that stayed where it was saved; the rest is left out.
                Assert.Equal(unsaved.Where(p => IsFallen(p) && savedKeys.Contains(StructureAppendQueue.Key(p))).Select(StructureAppendQueue.Key),
                    planned.Where(IsFallen).Select(StructureAppendQueue.Key));
            }
        }
        finally
        {
            BuiltBridges.Reset();
            RoadSpatialGrid.Clear();
        }
        Assert.True(moved > 0, "no piece of debris would have moved out of the road's corridor");
    }
}
