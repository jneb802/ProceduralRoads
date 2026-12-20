using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Can a player repair one of these bridges with ordinary vanilla pieces, and
/// pull a cart across the result?
///
/// The requirement is stronger than "no two pieces overlap": if every
/// intentionally missing pier and deck plate is replaced with a standard piece,
/// the result is a continuous, aligned, four-metre-wide walk from bank to
/// bank, stairs and approaches included. That is a claim about the EMITTED
/// pieces and their SNAP POINTS IN THREE DIMENSIONS, so it is asserted against
/// those -- a pitched plate's corners are not where a flat one's would be, and
/// the tests transform them the way the game does.
///
/// The snap offsets were measured off the prefabs in game (valheimCLI
/// `cli_piece_geometry`, logs/piece-geometry-*.txt):
///
///   wood_floor  2.000 x 0.130 x 2.000, snaps at its four corners (+-1, 0, +-1)
///   wood_beam   2.000 x 0.400 x 0.400, snaps at (+-1, 0, 0)
///   wood_pole2  0.400 x 2.000 x 0.400, snaps at (0, +-1, 0)
///   wood_stair  2.000 x 1.121 x 2.029, snaps HIGH at (+-1, 1, -1), LOW at (+-1, 0, +1)
/// </summary>
public class BridgeRepairabilityTests
{
    private const float Tol = 0.003f;

    /// <summary>A river of a chosen width between banks of chosen heights.
    /// The bank ground may be given its own profile so the ground under a
    /// stair's footprint can differ from the ground at the bank point. Each
    /// bank's top carries on <see cref="Lip"/> past its bank point (the far
    /// bank's past the deck's end, which stops short of it) over the
    /// water: the ground is read as the game renders it (BiomeBlendedHeight,
    /// the 1 m vertices joined by the mesh's triangles), and a bank point off
    /// the vertex grid with the bed straight under it put the bed's vertex in
    /// the mesh cell just outside the deck's end, a sheer cliff falling there
    /// that no bank has. The lip keeps every vertex of the cells a deck's end
    /// is walked off on the bank's own.</summary>
    private sealed class CrossingWorld : WorldGenerator
    {
        public Vector2 From, To;
        public float Bed = 26f;
        public float FromBankH = 32f;
        public float ToBankH = 32f;
        /// <summary>Ground height as a function of distance PAST the far bank
        /// (metres outward); null means flat at ToBankH.</summary>
        public Func<float, float>? FarApproach;
        /// <summary>Metres of fall per metre to the RIGHT of the crossing line,
        /// past the far bank. The bank falls away ACROSS the deck as well as
        /// along it, which is the only way the two lanes -- and the two corners
        /// of one step's foot edge -- can reach the dirt at different steps.</summary>
        public float CrossSlope = 0f;
        /// <summary>How far each bank's top carries on over the water: a mesh cell's diagonal.</summary>
        private const float Lip = 1.5f;

        public override float GetHeight(float wx, float wy)
        {
            Vector2 d = (To - From).normalized;
            float w = Vector2.Distance(From, To);
            Vector2 p = new(wx, wy);
            float t = Vector2.Dot(p - From, d);
            float lip = Mathf.Min(Lip, w / 4f);
            // The deck is built from the near bank in whole bays (BridgeLayout.BuiltLength): its far end stops the remainder
            // short of the far bank, so the far bank's top carries on the lip past the deck's end, not past the bank point.
            float farLip = Mathf.Min(Lip + w - BridgeLayout.BuiltLength(w), w / 4f);
            if (t <= lip) return FromBankH;
            if (t >= w - farLip)
            {
                float h = FarApproach != null ? FarApproach(Mathf.Max(0f, t - w)) : ToBankH;
                if (CrossSlope != 0f)
                {
                    float lateral = Vector2.Dot(p - From, new Vector2(-d.y, d.x));
                    h -= lateral * CrossSlope;
                }
                return h;
            }
            return Bed;
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;

        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            Vector2 d = (To - From).normalized;
            float w = Vector2.Distance(From, To);
            float t = Vector2.Dot(new Vector2(wx, wy) - From, d);
            weight = t > 0f && t < w ? 1f : 0f;
            width = weight > 0f ? w : 0f;
        }
    }

    private static (RoadCrossing crossing, CrossingWorld world) Crossing(
        float width, float headingDegrees = 0f, float fromBankH = 32f, float toBankH = 32f,
        float fairwayWidth = 0f, CrossingKind kind = CrossingKind.Bridge, FordStyle style = FordStyle.None,
        Func<float, float>? farApproach = null, float crossSlope = 0f)
    {
        float rad = headingDegrees * Mathf.PI / 180f;
        Vector2 dir = new(Mathf.Sin(rad), Mathf.Cos(rad));
        Vector2 from = new(-width * 0.5f * dir.x, -width * 0.5f * dir.y);
        Vector2 to = from + dir * width;
        var world = new CrossingWorld { From = from, To = to, FromBankH = fromBankH, ToBankH = toBankH, FarApproach = farApproach, CrossSlope = crossSlope };
        var crossing = RoadCrossing.Between(from, to, world.Bed, (from + to) * 0.5f, fairwayWidth, kind, style);
        return (crossing, world);
    }

    // ---- projections and snap helpers ----

    private static float AlongOf(RoadCrossing c, Vector3 p) =>
        Vector2.Dot(new Vector2(p.x, p.z) - c.FromBank, c.Direction);

    private static float LateralOf(RoadCrossing c, Vector3 p)
    {
        Vector2 side = new(-c.Direction.y, c.Direction.x);
        return Vector2.Dot(new Vector2(p.x, p.z) - c.FromBank, side);
    }

    private static List<StructurePiece> Of(IEnumerable<StructurePiece> plan, StructurePieceKind kind) =>
        plan.Where(p => p.Kind == kind).ToList();

    private static bool Coincide(Vector3 a, Vector3 b, float tol = 0.01f) => Vector3.Distance(a, b) <= tol;

    /// <summary>Whether a plate's two outer corners are the two snaps of one stringer at the walking surface on its side.</summary>
    private static bool RestsOnItsStringer(StructurePiece plate, List<StructurePiece> beams) =>
        beams.Any(b => b.Prefab == BridgeLayout.BeamPrefab && Mathf.Abs(b.Position.y - plate.Position.y) < 0.01f && SharedSnaps(plate, b) == 2);

    /// <summary>How many snap points of a land on snap points of b.</summary>
    private static int SharedSnaps(StructurePiece a, StructurePiece b, float tol = 0.01f)
    {
        var sa = BridgeLayout.SnapPoints(a);
        var sb = BridgeLayout.SnapPoints(b);
        return sa.Count(p => sb.Any(q => Coincide(p, q, tol)));
    }

    // ---- widths ----

    public static IEnumerable<object[]> BridgeWidths() => new List<object[]>
    {
        new object[] { 80f },      // exact multiple
        new object[] { 80.01f },   // remainder just above zero
        new object[] { 80.05f },   // the width that stacked two stations 5 cm apart
        new object[] { 80.6f },
        new object[] { 80.9f },    // just under half a span
        new object[] { 81.1f },    // just over
        new object[] { 81.9f },    // just under a full span
        new object[] { 77.51f },   // measured in game, remainder 1.51 m
        new object[] { 40f },
        new object[] { 127.6f },   // near the 128 m cap
    };

    public static IEnumerable<object[]> SpanWidths() => new List<object[]>
    {
        new object[] { 8f },
        new object[] { 8.05f },
        new object[] { 9.1f },
        new object[] { 9.5f },     // measured in game, remainder 1.50 m
        new object[] { 9.9f },
        new object[] { 2.05f },
        new object[] { 6f },
    };

    // ---- the complete layout, in 3D ----

    [Theory]
    [MemberData(nameof(BridgeWidths))]
    public void ACompletedBridgeIsOneContinuousAlignedWalk(float width) =>
        AssertRepairable(Crossing(width));

    [Theory]
    [MemberData(nameof(SpanWidths))]
    public void ACompletedFordSpanIsOneContinuousAlignedWalk(float width) =>
        AssertRepairable(Crossing(width, kind: CrossingKind.Ford, style: FordStyle.Span));

    // The sixteen headings a crossing that carries pieces may stand on
    // (RoadCrossing.Build turns it onto one); an off-grid bearing is not a
    // case the layout has to serve, because no such crossing is built.
    [Theory]
    [InlineData(0f)]
    [InlineData(22.5f)]
    [InlineData(90f)]
    [InlineData(202.5f)]
    public void ARotatedCrossingIsLaidOutTheSameWay(float heading) =>
        AssertRepairable(Crossing(77.51f, headingDegrees: heading));

    [Theory]
    [InlineData(32f, 34f)]      // 2 m of bank delta over 77.5 m
    [InlineData(34f, 32f)]
    [InlineData(31f, 33.5f)]    // the pathfinder's MaxBridgeBankDelta
    public void UnequalBanksGiveALevelDeckWalkedOffByTheStairs(float fromBankH, float toBankH)
    {
        var site = Crossing(77.51f, fromBankH: fromBankH, toBankH: toBankH);
        var plan = AssertRepairable(site);   // includes the level-rotation check

        // The deck is one height, the higher bank's, whatever the banks do.
        var decks = Of(plan, StructurePieceKind.Deck);
        float deckH = BridgeLayout.DeckHeight(site.crossing, site.world);
        Assert.InRange(deckH, Mathf.Max(fromBankH, toBankH) - Tol, Mathf.Max(fromBankH, toBankH) + Tol);
        foreach (var d in decks)
            Assert.InRange(d.Position.y, deckH - Tol, deckH + Tol);
        Assert.Equal(BridgeLayout.DeckSpan, BridgeLayout.StationSpacing());

        // The difference is walked off: each end's run is at least as many
        // steps as its own drop needs, at StairRise per step, and both land.
        // (Not "the lower bank has MORE steps": a deck end that stops short of
        // the bank spends its first step crossing the remainder, so a run can
        // be long for a reason that is not the drop.)
        // The ends' steps as the one end owner decides them (StructureEnds.Of): a deck flight lays them, not the
        // kit.
        (float dropFrom, float dropTo) = BridgeLayout.BankDrop(site.crossing, site.world);
        var (nearEnd, farEnd) = StructureEnds.Of(site.crossing, site.world, TestRecord.Current);
        foreach ((bool near, float drop) in new[] { (true, dropFrom), (false, dropTo) })
        {
            int steps = near ? nearEnd.Steps : farEnd.Steps;
            int needed = Mathf.CeilToInt(drop / StairLayout.PieceRise - 0.001f);
            Assert.True(steps >= needed,
                $"the {(near ? "near" : "far")} end drops {drop:F2} m but its run is {steps} step(s)");
        }
        Assert.Equal((true, true), BridgeLayout.StairRunsLand(site.crossing, site.world, TestRecord.Current));
    }

    [Fact]
    public void ASteepShortBridgeIsStillLevelAndStillLands()
    {
        // 2.5 m of bank delta over 8 m: the steepest the pathfinder allows, on
        // a short span. The deck stays level and the low end takes the steps.
        var site = Crossing(8.3f, fromBankH: 31f, toBankH: 33.5f);
        var plan = AssertRepairable(site);
        foreach (var d in Of(plan, StructurePieceKind.Deck))
            Assert.InRange(d.Position.y, 33.5f - Tol, 33.5f + Tol);
        Assert.Equal((true, true), BridgeLayout.StairRunsLand(site.crossing, site.world, TestRecord.Current));
    }

    [Fact]
    public void ACrossSlopedBankLandsEveryFootCornerSeparately()
    {
        // The bank falls away ACROSS the deck. At 1 m per metre the first
        // step's centre is exactly on the dirt in the right lane while its
        // OUTER foot corner, a metre further out, is a metre below it: the
        // centre rule lands here, the foot-edge rule marches one more step.
        // (At 0.5 the corner comes out exactly level with the foot and the two
        // rules agree, which is why this case is steep.) The stairs an end takes
        // are the one end owner's, read along its line (StructureEnds.Decide:
        // none here); whether a walker steps off it is the walk-onto owner's,
        // read across the whole edge (StructureEnds.WalksOntoItsRoad): the far
        // edge's lanes stand a metre over and under the bank, so the end is
        // not walked onto and a road meeting it is refused, never kept by an
        // extra stair (reject, never protect).
        var (crossing, world) = Crossing(64f, crossSlope: 1f);
        Assert.Equal(0, StructureEnds.Natural(crossing, world, TestRecord.Current).far.Steps);
        Assert.False(BridgeLayout.StairRunsLand(crossing, world, TestRecord.Current).far, "the far end across a bank falling 1 in 1 is walked onto");
    }

    /// <summary>The whole requirement, asserted on the emitted pieces' snaps.</summary>
    private List<StructurePiece> AssertRepairable((RoadCrossing crossing, CrossingWorld world) site)
    {
        (RoadCrossing crossing, CrossingWorld world) = site;
        var plan = BridgeStructures.SolveComplete(crossing, world, 4242, TestRecord.Current);
        Assert.NotEmpty(plan);

        float spacing = BridgeLayout.StationSpacing();
        int bays = BridgeLayout.Bays(crossing.Width);
        float built = BridgeLayout.BuiltLength(crossing.Width);

        // 0. Every piece a player could be asked to replace is one the vanilla
        //    hammer can actually produce. Player.UpdatePlacementGhost builds
        //    the ghost rotation as Quaternion.Euler(0, m_placeRotationDegrees *
        //    m_placeRotation, 0) and its snap path moves the ghost without
        //    turning it, so pitch and roll are both always zero: a pitched
        //    plate is unrepairable no matter how well it fits its neighbours.
        foreach (var piece in plan.Where(x => x.Kind != StructurePieceKind.Debris))
        {
            Assert.True(Mathf.Abs(piece.PitchDegrees) < 1e-4f,
                $"{piece.Prefab} at along {AlongOf(crossing, piece.Position):F2} is pitched {piece.PitchDegrees:F3} deg; the hammer places level");
            Assert.True(Mathf.Abs(piece.RollDegrees) < 1e-4f,
                $"{piece.Prefab} at along {AlongOf(crossing, piece.Position):F2} is rolled {piece.RollDegrees:F3} deg; the hammer places level");
            // ... and on one of the sixteen headings it can turn to.
            Assert.True(BridgeLayout.HeadingIsPlaceable(piece.YawDegrees, 0.06f),
                $"{piece.Prefab} at along {AlongOf(crossing, piece.Position):F2} stands at yaw {piece.YawDegrees:F2}, which is not a multiple of {BridgeLayout.PlaceableHeadingStep}");
        }

        // 1. Never longer than the crossing the pathfinder priced, and never
        //    more than one stair run short of it.
        Assert.True(built <= crossing.Width + Tol, $"built {built:F3} over a {crossing.Width:F3} m crossing");
        Assert.True(crossing.Width - built < BridgeLayout.DeckSpan + Tol, $"{crossing.Width - built:F3} m left unbridged");

        // 2. Two lanes, one plate per bay each, centred at +-LaneOffset.
        var decks = Of(plan, StructurePieceKind.Deck);
        var left = decks.Where(d => LateralOf(crossing, d.Position) < 0f).OrderBy(d => AlongOf(crossing, d.Position)).ToList();
        var right = decks.Where(d => LateralOf(crossing, d.Position) > 0f).OrderBy(d => AlongOf(crossing, d.Position)).ToList();
        Assert.Equal(bays, left.Count);
        Assert.Equal(bays, right.Count);
        foreach (var lane in new[] { left, right })
        {
            for (int i = 0; i < lane.Count; i++)
            {
                Assert.InRange(AlongOf(crossing, lane[i].Position), (i + 0.5f) * spacing - Tol, (i + 0.5f) * spacing + Tol);
                Assert.InRange(Mathf.Abs(LateralOf(crossing, lane[i].Position)), BridgeLayout.LaneOffset - Tol, BridgeLayout.LaneOffset + Tol);
            }
            // 3. Consecutive plates share their two edge snaps: in 3D, so a
            //    pitched plate's corner is where the next plate's corner is.
            for (int i = 0; i + 1 < lane.Count; i++)
                Assert.True(SharedSnaps(lane[i], lane[i + 1]) == 2,
                    $"plates {i} and {i + 1} share {SharedSnaps(lane[i], lane[i + 1])} snaps, not 2 (pitch {lane[i].PitchDegrees:F2})");
        }
        // 4. The two lanes meet along the centre seam: each bay's left and
        //    right plate share the two seam snaps.
        for (int i = 0; i < bays; i++)
            Assert.True(SharedSnaps(left[i], right[i]) == 2, $"bay {i}: lanes share {SharedSnaps(left[i], right[i])} snaps at the seam");

        // 5. Both ends: no kit lays an end's stairs (a short end's steps are its deck flight's, StructureEnds.ShortFlight, a
        //    staircase). An end the
        //    one end owner takes with no stairs (StructureEnds.Decide: its deck at the ground the road arrives on) is walked
        //    onto from its end plate, as the one walk-onto owner reads it across the end's edge (StructureEnds.WalksOntoItsRoad,
        //    through BridgeLayout.StairRunsLand).
        Assert.Empty(Of(plan, StructurePieceKind.Stair));
        var (nearEnd, farEnd) = StructureEnds.Of(crossing, world, TestRecord.Current);
        var (nearLands, farLands) = BridgeLayout.StairRunsLand(crossing, world, TestRecord.Current);
        if (nearEnd.Steps == 0) Assert.True(nearLands, "the near end has no stairs and is not walked onto from its plate");
        if (farEnd.Steps == 0) Assert.True(farLands, "the far end has no stairs and is not walked onto from its plate");

        // 7. Support: every plate rests on the stringer along its outer edge (its two outer corners on the stringer's two
        //    snaps), and every column's poles chain on their snaps down to the ground beneath it. A free span's stringers
        //    are carried from its abutments the same way. (The railing posts stand on the deck and the stairs' stringers:
        //    RailedBridgeTests asks every piece to be on a neighbour's snap.)
        var beams = Of(plan, StructurePieceKind.Beam);
        var posts = Of(plan, StructurePieceKind.Post).Where(p => p.Prefab == BridgeLayout.PostPrefab).ToList();
        foreach (var plate in decks)
            Assert.True(RestsOnItsStringer(plate, beams),
                $"plate at along {AlongOf(crossing, plate.Position):F2} rests on no stringer along its outer edge");
        foreach (var group in posts.GroupBy(p => (Mathf.Round(p.Position.x * 100f), Mathf.Round(p.Position.z * 100f))))
        {
            var column = group.OrderByDescending(p => p.Position.y).ToList();
            for (int i = 0; i + 1 < column.Count; i++)
                Assert.Equal(1, SharedSnaps(column[i], column[i + 1]));
            var lowest = column[column.Count - 1];
            // The ground the game shows: its mesh over the finished vertices, not the generator's ground between them. The foot
            // reaches it as the game grounds a piece (the one terrain contact, SupportGraph.Against: within its grown box).
            float ground = BuriedPieces.MeshHeight(lowest.Position.x, lowest.Position.z, StructureGround.Vertices(world, TestRecord.Current));
            float foot = lowest.Position.y - BridgeLayout.PostSegment * 0.5f;
            Assert.True(SupportGraph.Against(ground, ground, foot, foot) != SupportGraph.Terrain.Over,
                FormattableString.Invariant($"a post column does not reach the ground: its foot {foot:F2} over the ground {ground:F2} at along {AlongOf(crossing, lowest.Position):F2}"));
        }

        // 8. Cart clearance: between the deck's edge lines (where the stringers, rails, posts and columns stand), nothing
        //    but deck plates over the whole built length.
        foreach (var piece in plan.Where(p => p.Kind != StructurePieceKind.Deck && p.Kind != StructurePieceKind.Stair && p.Kind != StructurePieceKind.Debris))
        {
            float along = AlongOf(crossing, piece.Position);
            if (along < 0f || along > built) continue;
            Assert.True(Mathf.Abs(LateralOf(crossing, piece.Position)) >= BridgeLayout.DeckHalfWidth - 0.01f,
                $"{piece.Prefab} at along {along:F2}, {LateralOf(crossing, piece.Position):F2} across stands in the lanes");
        }

        return plan;
    }

    // ---- the pitched plate really is where the game would put it ----

    [Fact]
    public void ThePitchTransformMatchesPlainTrigonometry()
    {
        // Independent of SnapPoints: a plate pitched by theta has its +z corner
        // cos(theta) forward and -sin(theta) up (Unity's negative pitch tips
        // the nose up), and yaw turns local +z onto the crossing direction.
        var p = new StructurePiece { Prefab = BridgeLayout.DeckPrefab, Position = Vector3.zero, YawDegrees = 90f, PitchDegrees = -10f };
        var snaps = BridgeLayout.SnapPoints(p);
        float c = Mathf.Cos(10f * Mathf.PI / 180f), s = Mathf.Sin(10f * Mathf.PI / 180f);
        // yaw 90: local +z -> world +x, local +x -> world -z
        Assert.Contains(snaps, q => Coincide(q, new Vector3(c, s, -1f), 1e-4f));    // local (1,0,1)
        Assert.Contains(snaps, q => Coincide(q, new Vector3(-c, -s, 1f), 1e-4f));   // local (-1,0,-1)
    }

    // ---- weathering (StructureWear) ----

    [Fact]
    public void ABridgeNotWeatheredIsLaidWholeAtFullHealthItsGapOverTheRiverStillOpen()
    {
        var (crossing, world) = Crossing(77.51f, fairwayWidth: 30f);
        var whole = BridgeStructures.Solve(crossing, world, 4242, weathered: false, TestRecord.Current);
        var ruined = BridgeStructures.Solve(crossing, world, 4242, weathered: true, TestRecord.Current);
        var complete = BridgeStructures.SolveComplete(crossing, world, 4242, TestRecord.Current);
        Assert.All(whole, p => Assert.Equal(1f, p.HealthFraction));
        Assert.Contains(ruined, p => p.HealthFraction < 1f);
        bool InGap(StructurePiece p) => BridgeLayout.InNavigationGap(crossing, world, AlongOf(crossing, p.Position));
        Assert.DoesNotContain(whole, p => p.Kind == StructurePieceKind.Deck && InGap(p));
        // Every plate the ruin kept is laid, and those it lost; the gap (whole bays of the deck's grid) as the ruin opens it.
        var wholeDecks = whole.Where(p => p.Kind == StructurePieceKind.Deck).ToList();
        Assert.All(ruined.Where(p => p.Kind == StructurePieceKind.Deck), r => Assert.Contains(wholeDecks, w => Vector3.Distance(w.Position, r.Position) < 0.001f));
        Assert.True(wholeDecks.Count > ruined.Count(p => p.Kind == StructurePieceKind.Deck));
        Assert.True(wholeDecks.Count < complete.Count(p => p.Kind == StructurePieceKind.Deck));
    }

    // ---- ruin ----

    [Fact]
    public void LeftAndRightLanesAreRuinedIndependently_AndCarryTheirOwnHealth()
    {
        int both = 0, leftOnly = 0, rightOnly = 0, neither = 0;
        var healthPairs = new List<(float, float)>();
        for (int seed = 1; seed <= 40 && (both == 0 || leftOnly == 0 || rightOnly == 0 || neither == 0); seed++)
        {
            var (crossing, world) = Crossing(60f);
            var plan = BridgeStructures.Solve(crossing, world, seed, TestRecord.Current);
            var complete = BridgeStructures.SolveComplete(crossing, world, seed, TestRecord.Current);
            int bays = BridgeLayout.Bays(crossing.Width);
            var decks = Of(plan, StructurePieceKind.Deck);
            for (int i = 1; i + 1 < bays; i++)
            {
                // a bay with both stations standing is the only place a lane
                // decision is made, so ask the complete plan where the bay is
                float along = (i + 0.5f) * BridgeLayout.StationSpacing();
                var l = decks.FirstOrDefault(d => Mathf.Abs(AlongOf(crossing, d.Position) - along) < 0.05f && LateralOf(crossing, d.Position) < 0f);
                var r = decks.FirstOrDefault(d => Mathf.Abs(AlongOf(crossing, d.Position) - along) < 0.05f && LateralOf(crossing, d.Position) > 0f);
                // The bay stands when both its stringers are laid (both its stations carry the deck).
                float deckH = BridgeLayout.DeckHeight(crossing, world);
                bool stationsStand = Of(plan, StructurePieceKind.Beam).Count(b => Mathf.Abs(AlongOf(crossing, b.Position) - along) < 0.05f
                    && Mathf.Abs(b.Position.y - deckH) < 0.01f) == 2;
                if (!stationsStand) continue;
                if (l != null && r != null) { both++; healthPairs.Add((l.HealthFraction, r.HealthFraction)); }
                else if (l != null) leftOnly++;
                else if (r != null) rightOnly++;
                else neither++;
            }
        }
        Assert.True(both > 0 && leftOnly > 0 && rightOnly > 0 && neither > 0,
            $"all four lane states should occur: both={both} left={leftOnly} right={rightOnly} neither={neither}");
        Assert.Contains(healthPairs, hp => Mathf.Abs(hp.Item1 - hp.Item2) > 0.05f);
    }

    [Fact]
    public void EverySurvivingPlateStillRestsOnItsStringer()
    {
        // Asymmetric ruin must not leave a plate hanging: a plate exists only
        // where its bay's stringers are laid, whatever happened to the other lane.
        for (int seed = 1; seed <= 12; seed++)
        {
            var (crossing, world) = Crossing(77.51f, fairwayWidth: 30f);
            var plan = BridgeStructures.Solve(crossing, world, seed, TestRecord.Current);
            var beams = Of(plan, StructurePieceKind.Beam);
            foreach (var plate in Of(plan, StructurePieceKind.Deck))
                Assert.True(RestsOnItsStringer(plate, beams), $"seed {seed}: a surviving plate at along {AlongOf(crossing, plate.Position):F2} rests on no stringer");
        }
    }

    [Fact]
    public void RuinIsStableUnderReplayAndKeyedByPiece()
    {
        var (crossing, world) = Crossing(77.51f, fairwayWidth: 30f);
        var a = BridgeStructures.Solve(crossing, world, 99, TestRecord.Current);
        var b = BridgeStructures.Solve(crossing, world, 99, TestRecord.Current);
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i].Prefab, b[i].Prefab);
            Assert.True(Coincide(a[i].Position, b[i].Position, 1e-5f));
            Assert.Equal(a[i].HealthFraction, b[i].HealthFraction);
        }
        // Keyed by (bay, side, role): a decision does not move when an
        // unrelated one is asked first or not at all.
        var r = new BridgeLayout.Ruin(99, crossing);
        Assert.Equal(r.Roll(5, BridgeLayout.Ruin.Left, BridgeLayout.Ruin.RoleDeck), r.Roll(5, BridgeLayout.Ruin.Left, BridgeLayout.Ruin.RoleDeck));
        Assert.NotEqual(r.Roll(5, BridgeLayout.Ruin.Left, BridgeLayout.Ruin.RoleDeck), r.Roll(5, BridgeLayout.Ruin.Right, BridgeLayout.Ruin.RoleDeck));
        Assert.NotEqual(r.Roll(5, BridgeLayout.Ruin.Left, BridgeLayout.Ruin.RoleDeck), r.Roll(6, BridgeLayout.Ruin.Left, BridgeLayout.Ruin.RoleDeck));
        // and a different seed ruins differently
        var c = BridgeStructures.Solve(crossing, world, 100, TestRecord.Current);
        Assert.True(c.Count != a.Count || c.Where((p, i) => !Coincide(p.Position, a[i].Position) || p.HealthFraction != a[i].HealthFraction).Any());
    }

    [Fact]
    public void TheNavigationGapIsReportedApartFromRuin()
    {
        var (crossing, world) = Crossing(77.51f, fairwayWidth: 30f);
        var plan = BridgeStructures.Solve(crossing, world, 7, TestRecord.Current);
        float mid = crossing.Along(crossing.FairwayCenter);
        Assert.True(BridgeLayout.InNavigationGap(crossing, world, mid));
        Assert.False(BridgeLayout.InNavigationGap(crossing, world, 1f));
        Assert.DoesNotContain(plan, p => p.Kind == StructurePieceKind.Deck && BridgeLayout.InNavigationGap(crossing, world, AlongOf(crossing, p.Position)));
        Assert.Contains(BridgeStructures.SolveComplete(crossing, world, 7, TestRecord.Current), p => p.Kind == StructurePieceKind.Deck && BridgeLayout.InNavigationGap(crossing, world, AlongOf(crossing, p.Position)));
    }

    [Theory]
    [MemberData(nameof(BridgeWidths))]
    public void EveryPieceTheGameBuildsStandsWhereTheCompletedBridgeHasOne(float width)
    {
        var (crossing, world) = Crossing(width, fairwayWidth: 30f);
        var complete = BridgeStructures.SolveComplete(crossing, world, 99, TestRecord.Current);
        var built = BridgeStructures.Solve(crossing, world, 99, TestRecord.Current);
        Assert.True(complete.Count > built.Count);
        foreach (StructurePiece piece in built.Where(p => p.Kind is StructurePieceKind.Deck or StructurePieceKind.Beam or StructurePieceKind.Stair))
            Assert.True(complete.Any(c => c.Prefab == piece.Prefab && Coincide(c.Position, piece.Position)),
                $"{piece.Kind} at {piece.Position} is not on the completed bridge's grid");
    }

    // ---- the ground under a moved stair ----

    [Fact]
    public void AFarStairWhoseGroundDiffersFromTheBankStillReachesTheDirt()
    {
        // The far stair is anchored one remainder inward of the bank; the
        // ground under its steps is not the ground at the bank point. Here the
        // approach drops 1.5 m two metres past the bank. The end owner
        // (StructureEnds.Decide) reads the ground the road arrives on from
        // each foot outward, not the bank point: one stair, its foot in the
        // dirt and within half a rise of the road arriving beyond it (never a
        // second stair to 0.9 m under the road).
        var site = Crossing(77.51f, farApproach: past => past < 2f ? 32f : 30.5f);
        var plan = AssertRepairable(site);
        StructureEnds.End end = StructureEnds.Of(site.crossing, site.world, TestRecord.Current).far;
        // One stair, as the end owner decides it (its deck flight lays it).
        Assert.Equal(1, end.Steps);
        float arrival = StructureEnds.Arrival(end.Meet, -end.Up, BridgeLayout.Generator(site.world));
        Assert.True(Mathf.Abs(end.MeetHeight - arrival) <= StairLayout.StairFitsFrom, $"the foot at {end.MeetHeight:F2} m, the road arriving at {arrival:F2} m");
    }

    // ---- migration ----

    [Fact]
    public void TheLayoutVersionIsPinned()
    {
        // This pin exists to FORCE the question on every geometry change, not
        // to record a number. Layout 4: the navigation gap went 20 m -> 16 m
        // (moves every bridge over a sailable channel) and free spans changed
        // narrow ones again. Layout 5: a Mistlands crossing 6 m or more over the
        // ground or water is a Dvergr viaduct (DvergrViaduct), not wood. Layout 6: a viaduct's deck and end
        // stairs come from the road's arrival (StructureEnds), its navigation bay is two bays wide, its ruin is vanilla's.
        // Layout 7: a viaduct's ruin halfway back to layout 5's and every piece damaged like vanilla's locations.
        // Layout 8: a Mistlands bridge under the viaduct floor is built from the Dvergr pier's wood (DvergrWoodBridge).
        // Layout 9: the Dvergr wood kit on its pieces' measured sizes, damaged like the vanilla harbour, on Mistlands ford spans.
        // Layout 10: both Dvergr kits checked against the vanilla prefabs (stringers into the planks, measured sizes, roll), and flair.
        // Layout 11: a low Meadows, Black Forest or Plains bridge is one of the two railed wooden kits (BridgeLayout.RailedKit).
        // Layout 12: every bridge and every ford span outside the Mistlands is railed, free spans and
        // stations over the support ceiling without columns, the navigation gap in whole bays of the kit's grid.
        // Layout 13: from the Black Forest on, a bridge or ford span the stone kit fits may be stone (BridgeLayout.StoneFits).
        // Layout 14: about half the viaducts a step or two over their banks, a river viaduct's deck on past its bay piers.
        // Layout 15: every viaduct piece held by the game's support rule: 8 m bays where 16 m ones fall short, a navigation
        // bay's middle walked on iron, ornaments the rule leaves hanging not laid, piers at most 22 m.
        // Layout 16: an end's stairs are its deck flight's, with no stepped black marble parapet of the kit's own.
        // If you are here because this failed, the question
        // is "did the emitted shape move?", and if it did the answer is a bump.
        Assert.Equal(16, BridgeLayout.LayoutVersion);
        // What a bump does to a saved world: BridgeLayoutTests.AStaleLayoutLeavesSpawnedZonesAlone.
    }

    // ---- the two earlier policies, kept as arithmetic ----

    [Theory]
    [InlineData(80.05f)]
    [InlineData(80.6f)]
    [InlineData(2.05f)]
    public void NeitherEarlierPolicyGotBothEndsRight(float width)
    {
        const float span = BridgeLayout.DeckSpan;
        int aCount = Mathf.CeilToInt(width / span) + 1;
        float aLast = Mathf.Min((aCount - 1) * span, width);
        float aPrev = Mathf.Min((aCount - 2) * span, width);
        Assert.True(aLast - aPrev < span * 0.5f, $"policy A was supposed to stack stations at width {width}");
        float bStairGap = width - aPrev;
        Assert.True(bStairGap > 0.01f, $"policy B was supposed to leave an end gap at width {width}");
        float[] alongs = BridgeLayout.StationsAlong(width);
        for (int i = 0; i + 1 < alongs.Length; i++)
            Assert.InRange(alongs[i + 1] - alongs[i], span - Tol, span + Tol);
        Assert.True(width - alongs[alongs.Length - 1] < span);
        Assert.True(alongs[alongs.Length - 1] <= width + Tol);
    }
}
