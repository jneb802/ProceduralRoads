using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using StepValley = ProceduralRoads.Tests.DvergrViaductEndStairTests.StepValley;

namespace ProceduralRoads.Tests;

/// <summary>
/// A black marble viaduct's parapet at its ends: met level, the parapet runs on past each deck end onto the bank
/// (DvergrViaduct.BankParapet). A short end's steps are no kit's but the deck flight's (StructureEnds.ShortFlight), railed
/// in the flight's own kit, so no end stairs' parapet is laid by the viaduct.
/// </summary>
public sealed class DvergrViaductParapetTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly RoadRules? _config = RoadRules.AmbientForTests;

    public DvergrViaductParapetTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = _config;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>A viaduct at grade both ends: no stairs, so no stairs' parapet; only the parapet run on past each deck end
    /// onto the bank (DvergrViaduct.BankParapet), a parapet piece each side two modules out, on the level bank no black
    /// marble under it but the deck's course carried on under its cap flush with the road (flush with the ground: the game
    /// grounds it, so it is laid, BuriedPieces.Buried).</summary>
    [Fact]
    public void AViaductAtGradeHasOnlyItsBankParapet()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { ViaductRaiseShare = 0f };
        var world = new StepValley { Depth = _ => 18f };
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        var (near, far) = DvergrViaduct.Ends(c, world, TestRecord.Current);
        Assert.Equal((0, 0), (near.Steps, far.Steps));
        List<StructurePiece> pieces = DvergrViaduct.SolveComplete(c, world, world.GetSeed(), TestRecord.Current);
        foreach (StructurePiece p in pieces.Where(p => p.Prefab == StairRailing.ParapetHalfCoursePrefab))
            Assert.True(Mathf.Abs(p.Position.y + DvergrViaduct.Extents(p.Prefab).y - near.Height) < 0.01f
                || Mathf.Abs(p.Position.y + DvergrViaduct.Extents(p.Prefab).y - far.Height) < 0.01f, $"{p.Prefab} at {p.Position} under the road");
        List<StructurePiece> bases = pieces.FindAll(p => p.Prefab == StairRailing.ParapetPrefab);
        Assert.Equal(4, bases.Count);
        foreach (StructureEnds.End end in new[] { near, far })
        {
            Vector2 side = new(-end.Up.y, end.Up.x);
            foreach (int s in new[] { -1, 1 })
                Assert.Contains(bases, p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), end.Edge - end.Up * 3f + side * (s * 2.5f)) < 0.01f);
        }
    }

    /// <summary>Sloping sides of a 4 m viaduct deck flight (two steps down from a deck edge at x = 4355.222, y = 47.063,
    /// bank falling south and rising north) receive the stepped black marble parapet (ParapetPrefab and ParapetCapPrefab),
    /// with zero wooden posts or rails and no vertical ParapetCoursePrefab/ParapetHalfCoursePrefab wall courses dropped
    /// below the steps (StairSupport owns supporting the staircase).</summary>
    [Fact]
    public void ViaductDeckFlightSlopingSidesGetSteppedBlackMarbleParapet()
    {
        float Ground(int x, int z) => z switch
        {
            >= -4989 => 46.2f,
            -4990 => 45.8f,
            -4991 => 45.5f,
            -4992 => 45.2f,
            -4993 => 45.0f,
            -4994 => 44.5f,
            _ => 43.5f,
        };
        var walking = new List<StructurePiece>();
        // Two 4 m wide steps climbing east (+x, local -z east -> yaw 270) up to x = 4355.222, y = 47.063.
        foreach (int k in new[] { 0, 1 })
            foreach (float lane in new[] { -1f, 1f })
                walking.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep,
                    Prefab = StairKit.BlackMarble.Stair,
                    Position = new Vector3(4355.222f - (2 * k + 1), 47.063f - (k + 1), -4992f + lane),
                    YawDegrees = 270f,
                });
        var ends = new[] { new StairEnd(new Vector2(4351.222f, -4992f), new Vector2(4351.222f, -4992f), false) };
        List<StructurePiece> laid = StairRailing.Lay(StairKit.BlackMarble, walking, ends, Ground, width: StairWidth.TwoStairsMetres);

        Assert.DoesNotContain(laid, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        Assert.DoesNotContain(laid, p => p.Prefab == StairRailing.ParapetCoursePrefab || p.Prefab == StairRailing.ParapetHalfCoursePrefab);
        var expected = new (string prefab, Vector3 at)[]
        {
            (StairRailing.ParapetPrefab, new(4352.222f, 46.063f, -4994.5f)),
            (StairRailing.ParapetPrefab, new(4352.222f, 46.063f, -4989.5f)),
            (StairRailing.ParapetPrefab, new(4354.222f, 47.063f, -4994.5f)),
            (StairRailing.ParapetPrefab, new(4354.222f, 47.063f, -4989.5f)),
            (StairRailing.ParapetCapPrefab, new(4353.722f, 46.563f, -4994.5f)),
            (StairRailing.ParapetCapPrefab, new(4353.722f, 46.563f, -4989.5f)),
            (StairRailing.ParapetCapPrefab, new(4355.722f, 47.563f, -4994.5f)),
            (StairRailing.ParapetCapPrefab, new(4355.722f, 47.563f, -4989.5f)),
        };
        Assert.Equal(expected.Length, laid.Count);
        foreach (var (prefab, at) in expected)
            Assert.True(laid.Count(p => p.Prefab == prefab && Vector3.Distance(p.Position, at) < 0.01f && Apart(p.YawDegrees, 180f) < 0.1f) == 1,
                $"missing {prefab} at {at} yaw 180; laid: {Say(laid)}");

        // When the viaduct deck stands beside the top step (MetAtEnds), the deck-corner cap (already laid by
        // DvergrViaduct.BankParapet) is not duplicated, while the mid-flight cap under step 0 remains.
        var deck = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor, Position = new Vector3(4356.222f, 46.563f, -4993f), YawDegrees = 90f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor, Position = new Vector3(4356.222f, 46.563f, -4991f), YawDegrees = 90f },
        };
        List<StructurePiece> withDeck = StairRailing.Lay(StairKit.BlackMarble, walking, ends, Ground, beside: deck, width: StairWidth.TwoStairsMetres);
        Assert.DoesNotContain(withDeck, p => p.Prefab == StairRailing.ParapetCapPrefab && Mathf.Abs(p.Position.x - 4355.722f) < 0.05f);
        Assert.Equal(2, withDeck.Count(p => p.Prefab == StairRailing.ParapetCapPrefab && Mathf.Abs(p.Position.x - 4353.722f) < 0.05f));
    }

    /// <summary>
    /// A short deck flight (2 or 3 rises, 4 m wide) off a viaduct's deck edge at x = 0, the deck's surface at 50, down from the
    /// deck (its top step meets the deck) or up from it (its foot step meets the deck, the mirror), with the road's ramp levelled
    /// under it from the flight's low end to its high end: the ramp reaches each step's walking surface at its middle, half a step
    /// over its underside (never a flight off a Mistlands viaduct laid with no parapet at all). Where
    /// the ramp is the road's width and the ground falls away beside the flight, every step stands over a drop beside it: each is
    /// railed on both sides (StairRailing.InTheGround judges a step by the drop beside it as well as its tread). Where the ramp
    /// runs on as wide on either side, the flight stands in the ground: it is railed nowhere.
    /// </summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void AShortDeckFlightOverTheRoadsRampIsRailedWhereTheGroundFallsAwayBesideIt(int rises, bool climbs)
    {
        const float deck = 50f;
        // Low end of the flight (x) and its walking height there: down from the deck, the foot at x = -2 * rises; up from it,
        // the foot on the deck's edge at x = 0.
        float lowX = climbs ? 0f : -2f * rises, lowY = climbs ? deck : deck - rises;
        float Ramp(float x) => lowY + Mathf.Clamp(x - lowX, 0f, 2f * rises) / 2f;
        var walking = new List<StructurePiece>();
        for (int k = 0; k < rises; k++)
            foreach (float lane in new[] { -1f, 1f })
                walking.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair,
                    Position = new Vector3(lowX + 2 * k + 1, lowY + k, lane), YawDegrees = 270f,
                });
        // The deck's last row, two floors abreast at its surface, beside the flight's top (down) or foot (up).
        float deckX = climbs ? -1f : 1f;
        var deckRow = new List<StructurePiece>();
        foreach (float lane in new[] { -1f, 1f })
            deckRow.Add(new StructurePiece
            {
                Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor,
                Position = new Vector3(deckX, deck - StairKit.BlackMarble.FloorTop, lane), YawDegrees = 90f,
            });
        Vector2 roadEnd = new(climbs ? 2f * rises : lowX, 0f);
        var ends = new[] { new StairEnd(roadEnd, roadEnd, false) };

        // The road's ramp, 4 m wide: the ground 3 m under it from a metre out of the flight's side.
        float Falling(int x, int z) => Mathf.Abs(z) <= 2 ? Ramp(x) : Ramp(x) - 3f;
        List<StructurePiece> railed = StairRailing.Lay(StairKit.BlackMarble, walking, ends, Falling, beside: deckRow, width: StairWidth.TwoStairsMetres);
        for (int k = 0; k < rises; k++)
            foreach (float side in new[] { -2.5f, 2.5f })
            {
                float stepX = lowX + 2 * k + 1;
                Assert.True(railed.Count(p => p.Prefab == StairRailing.ParapetPrefab && Mathf.Abs(p.Position.x - stepX) < 0.01f
                    && Mathf.Abs(p.Position.z - side) < 0.01f) == 1, $"step {k} side {side}: no parapet; laid: {Say(railed)}");
            }

        // The ramp as wide on both sides: the flight stands in the ground, its steps' treads and sides alike.
        float Buried(int x, int z) => Ramp(x);
        Assert.Empty(StairRailing.Lay(StairKit.BlackMarble, walking, ends, Buried, beside: deckRow, width: StairWidth.TwoStairsMetres));
    }

    /// <summary>Floors, landings and turns on a black marble staircase receive black marble block courses at the open floor
    /// and wedge edges down to the ground, with zero wooden posts or rails and no parapet block intruding onto the walk;
    /// stone staircases keep wooden railings.</summary>
    [Fact]
    public void ParapetFloorsLandingsAndTurnsLayBlockCoursesWithNoPostsWhileStoneKeepsWood()
    {
        float Ground(int x, int z) => 34f;
        float StoneGround(int x, int z) => 39f;
        // 4 m wide flight climbing north (+z) onto an elevated landing at y = 42, then turning 45 degrees east.
        var headings = new[] { 0f, 0f, 0f, 0f, 45f, 45f };
        var kinds = new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing, StairPieceKind.Landing, StairPieceKind.Stair, StairPieceKind.Stair };
        StairPlan bmPlan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, headings, StairKit.BlackMarble, (x, z) => 34f, kinds, StairWidth.TwoStairsMetres);
        StairPlan stonePlan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, headings, StairKit.Stone, (x, z) => 39f, kinds, StairWidth.TwoStairsMetres);
        StairRun parapetRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(bmPlan.End.x, bmPlan.End.z), bmPlan.Width, bmPlan, StairKit.BlackMarble);
        StairRun woodRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(stonePlan.End.x, stonePlan.End.z), stonePlan.Width, stonePlan, StairKit.Stone);

        List<StructurePiece> parapetDressed = StairKit.BlackMarble.Dress(parapetRun, (x, z) => 34f, Ground, weathered: false);
        List<StructurePiece> parapetWeathered = StairKit.BlackMarble.Dress(parapetRun, (x, z) => 34f, Ground, weathered: true);
        List<StructurePiece> woodDressed = StairKit.Stone.Dress(woodRun, (x, z) => 39f, StoneGround, weathered: false);

        List<StructurePiece> parapetRailing = parapetDressed.FindAll(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post);
        Assert.NotEmpty(parapetRailing);
        Assert.DoesNotContain(parapetRailing, p => p.Kind == StructurePieceKind.Post);
        Assert.DoesNotContain(parapetRailing, p => p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        Assert.Contains(parapetRailing, p => p.Prefab == StairRailing.ParapetPrefab);
        Assert.Contains(parapetRailing, p => p.Prefab == StairRailing.ParapetHalfCoursePrefab);
        // StairRailing never drops 2x2x2 support courses below walking pieces (StairSupport owns supporting the staircase).
        Assert.DoesNotContain(parapetRailing, p => p.Prefab == StairRailing.ParapetCoursePrefab);

        // Floor-edge parapet blocks stand above the landing surface (y = 42.5) outside the 4 m walk (|x| >= 2.45).
        Assert.Contains(parapetRailing, p => p.Prefab == StairRailing.ParapetHalfCoursePrefab
            && Mathf.Abs(p.Position.y - 42.5f) < 0.05f && Mathf.Abs(p.Position.x) >= 2.45f);
        // No parapet piece at or above walking height intrudes inside the landing's 4 m walk (|x| < 1.9, z in [4.1, 7.9]).
        Assert.DoesNotContain(parapetRailing, p => p.Position.y >= 42.0f && Mathf.Abs(p.Position.x) < 1.9f
            && p.Position.z > 4.1f && p.Position.z < 7.9f);
        // No parapet piece drops below the lowest walked piece's underside (y = 40.0).
        Assert.DoesNotContain(parapetRailing, p => p.Position.y - DvergrViaduct.Extents(p.Prefab).y < 40.0f - 0.01f);
        // Every dressed parapet piece holds at or above HoldMargin in SupportGraph.
        foreach (ViaductSupport.Held h in StairSupport.Holding(parapetDressed, Ground))
            if (h.Piece.Kind == StructurePieceKind.Beam)
                Assert.True(!h.Falls && h.Share >= DvergrViaduct.HoldMargin,
                    FormattableString.Invariant($"{h.Piece.Prefab} at {h.Piece.Position} share {h.Share:F2}"));

        // Weathering occasionally drops top-only masonry parapet pieces while keeping beside-floor blocks
        // that carry a top parapet block above them intact.
        int wornParapetCount = parapetWeathered.Count(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post);
        Assert.InRange(wornParapetCount, 1, parapetRailing.Count - 1);
        Assert.DoesNotContain(parapetWeathered, p => p.Prefab == StairRailing.ParapetCoursePrefab);

        // Stone keeps wooden posts and rails and lays no parapet pieces.
        List<StructurePiece> woodRailing = woodDressed.FindAll(p => p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post);
        Assert.Contains(woodRailing, p => p.Kind == StructurePieceKind.Post && p.Prefab == BridgeLayout.RailPostPrefab);
        Assert.Contains(woodRailing, p => p.Prefab == BridgeLayout.StairRailPrefab);
        Assert.DoesNotContain(woodRailing, p => p.Prefab == StairRailing.ParapetPrefab);
    }

    /// <summary>A 90-degree outer corner of a 4 m floor row closes the 1 m corner notch with ParapetCapPrefab blocks down to the ground,
    /// with no wooden posts.</summary>
    [Fact]
    public void ParapetOuterFloorCornerClosesNotchWithCapBlocksAndNoPosts()
    {
        float Ground(int x, int z) => 38f;
        // A row of two 2x2 floors at (-1 and 1, 40.5, 1) (surface = 41, ground = 38), the row's four outer edges open so all four outer corners are closed.
        var walking = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor, Position = new Vector3(-1f, 40.5f, 1f), YawDegrees = 0f },
            new() { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor, Position = new Vector3(1f, 40.5f, 1f), YawDegrees = 0f },
        };
        List<StructurePiece> laid = StairRailing.Lay(StairKit.BlackMarble, walking, Array.Empty<StairEnd>(), Ground, width: StairWidth.TwoStairsMetres);
        Assert.DoesNotContain(laid, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        // Six 2x1x1 parapet blocks along the 4 outer edges (a block each side, two each end) at surface + 0.5 = 41.5 and six beside-floor blocks at 40.5.
        Assert.Equal(6, laid.Count(p => p.Prefab == StairRailing.ParapetHalfCoursePrefab && Mathf.Abs(p.Position.y - 41.5f) < 0.01f));
        Assert.Equal(6, laid.Count(p => p.Prefab == StairRailing.ParapetHalfCoursePrefab && Mathf.Abs(p.Position.y - 40.5f) < 0.01f));
        // Four 1x1 corner caps at (+-2.5, 41.5, 1 +- 1.5) plus one beside-floor cap at 40.5 (never extending below floor underside 40.0).
        foreach (float sx in new[] { -2.5f, 2.5f })
            foreach (float sz in new[] { -0.5f, 2.5f })
            {
                Assert.Contains(laid, p => p.Prefab == StairRailing.ParapetCapPrefab
                    && Vector3.Distance(p.Position, new Vector3(sx, 41.5f, sz)) < 0.01f);
                Assert.Contains(laid, p => p.Prefab == StairRailing.ParapetCapPrefab
                    && Vector3.Distance(p.Position, new Vector3(sx, 40.5f, sz)) < 0.01f);
            }
        // Zero 2x2x2 courses and zero pieces below floor underside (y = 40.0).
        Assert.DoesNotContain(laid, p => p.Prefab == StairRailing.ParapetCoursePrefab);
        Assert.DoesNotContain(laid, p => p.Position.y - DvergrViaduct.Extents(p.Prefab).y < 40.0f - 0.01f);
    }

    /// <summary>All black marble staircases (Dvergr viaduct deck flights and standalone Mistlands staircases alike) unify onto
    /// StairKit.BlackMarble with RailingKind.Parapet.</summary>
    [Fact]
    public void AllBlackMarbleStaircasesUseTheParapetKit()
    {
        Assert.Same(StairKit.BlackMarble, BridgeStructures.StairKitOf(BridgeStructures.Kit.DvergrViaduct));
        Assert.Null(BridgeStructures.StairKitOf(BridgeStructures.Kit.Stone));
        Assert.Equal(StairKit.RailingKind.Parapet, StairKit.BlackMarble.Railing);
        Assert.Equal(StairKit.RailingKind.Wood, StairKit.Stone.Railing);
        Assert.Equal(StairKit.RailingKind.Wood, StairKit.Wood.Railing);
        Assert.Equal(StairKit.RailingKind.None, StairKit.DvergrWood.Railing);

        // Standalone Mistlands road staircases choose BlackMarble (parapet railings).
        var world = new StepValley { Depth = _ => 18f };
        StairKit standalone = StairKit.ForLine(new[] { new Vector2(0f, 0f), new Vector2(10f, 0f) }, (x, z) => world.GetBiome(x, z));
        Assert.Same(StairKit.BlackMarble, standalone);
        Assert.Equal(StairKit.RailingKind.Parapet, standalone.Railing);

        // Save/load round-trip preserves BlackMarble by name and number.
        Assert.Same(StairKit.BlackMarble, StairKit.Named(StairKit.BlackMarble.Name));
        Assert.Same(StairKit.BlackMarble, StairKit.Numbered(StairKit.BlackMarble.Number));
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 4f), Width = StairWidth.TwoStairsMetres, Kit = StairKit.BlackMarble };
        foreach (float lane in new[] { -1f, 1f }) run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair, Position = new Vector3(lane, 40f, 1f), YawDegrees = 0f });
        StairStructures.Reset();
        StairStructures.Add(run);
        List<StairRun> parsed = StairStructures.Parse(StairStructures.Serialize());
        Assert.Same(StairKit.BlackMarble, Assert.Single(parsed).Kit);
        StairStructures.Reset();
    }

    /// <summary>
    /// A parapet deck flight read back from a save (<see cref="StairRun.DeckTop"/> null), including a stair-gate flight whose
    /// <see cref="StairRun.From"/>/<see cref="StairRun.To"/> is the bank cell 1 m off the deck edge while
    /// <see cref="StairRun.FromMeet"/>/<see cref="StairRun.ToMeet"/> meets <see cref="StructureEnds.End.Edge"/> (as at a
    /// viaduct's west end at (-9608, -608)): neither <see cref="StairRailing.Lay"/> nor
    /// <see cref="DvergrViaduct.BankParapet"/> walls off the 4 m viaduct-to-flight doorway, for both a floor-top turning flight
    /// and a straight-out step-top flight.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeckFlightReadBackByMeetEndNeverWallsOffViaductDoorway(bool floorTop)
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var registry = (List<RoadCrossing>)typeof(RoadNetworkGenerator).GetField("m_roadCrossings", flags)!.GetValue(null)!;
        float deckY = 66.438f;
        float Ground(int x, int z) => 56f;
        var edge = new Vector2(-9649f, -608f);
        var up = new Vector2(1f, 0f); // from flight toward viaduct deck (+X)
        var bank = edge + up;         // (-9648, -608): ToBank, 1 m past edge onto the deck
        var farEnd = new StructureEnds.End(edge, up, deckY, 0);
        var nearEnd = new StructureEnds.End(new Vector2(-9567f, -608f), -up, deckY, 0);
        var crossing = new RoadCrossing
        {
            FromBank = new Vector2(-9568f, -608f), ToBank = bank,
            FromEnd = nearEnd, ToEnd = farEnd,
        };
        var run = new StairRun
        {
            From = bank, To = new Vector2(-9680f, -624f),
            FromMeet = edge, ToMeet = new Vector2(-9680f, -624f),
            Width = StairWidth.TwoStairsMetres,
            Kit = StairKit.BlackMarble,
            DeckTop = null, // as read back from save
        };
        if (floorTop)
        {
            // Stop 3 pattern: top row is two 2x2 blackmarble_floor pieces flush with end.Edge (x = -9649), then stairs descending west.
            foreach (float z in new[] { -607f, -609f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairFloor, Prefab = StairKit.BlackMarble.Floor,
                    Position = new Vector3(-9650f, deckY - StairKit.BlackMarble.FloorTop, z), YawDegrees = 90f,
                });
            foreach (float z in new[] { -607f, -609f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair,
                    Position = new Vector3(-9652f, deckY - StairLayout.PieceRise, z), YawDegrees = 270f,
                });
        }
        else
        {
            // Straight-out step-top flight: top row is two stairs ascending +X directly onto end.Edge.
            foreach (float z in new[] { -607f, -609f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair,
                    Position = new Vector3(-9650f, deckY - StairLayout.PieceRise, z), YawDegrees = 270f,
                });
            foreach (float z in new[] { -607f, -609f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair,
                    Position = new Vector3(-9652f, deckY - 2f * StairLayout.PieceRise, z), YawDegrees = 270f,
                });
        }
        try
        {
            StairStructures.Reset();
            registry.Clear();
            registry.Add(crossing);
            StairStructures.Add(run);

            // DeckTopOf finds the deck via FromMeet even though From is 1 m away at ToBank.
            Assert.Equal((edge, up, deckY), StairStructures.DeckTopOf(run));
            Assert.True(StairStructures.MeetsDeckEnd(run, farEnd));

            // Dress with MetAtEnds (as StairStructures.Dresser does on world load): zero parapet pieces across the 4 m doorway.
            List<StructurePiece> beside = StairStructures.MetAtEnds(run, Array.Empty<StairRun>());
            List<StructurePiece> dressed = StairKit.BlackMarble.Dress(run, (x, z) => 56f, Ground, weathered: false, beside: beside);
            List<StructurePiece> doorwayBlocks = dressed.FindAll(p =>
                p.Kind is StructurePieceKind.Beam or StructurePieceKind.Post
                && Mathf.Abs(p.Position.x - (edge.x + 0.5f)) < 0.75f
                && Mathf.Abs(p.Position.z - edge.y) < StairWidth.TwoStairsMetres / 2f - 0.1f
                && p.Position.y >= deckY - 0.1f);
            Assert.True(doorwayBlocks.Count == 0, "StairRailing walled off viaduct doorway: " + Say(doorwayBlocks));

            // DvergrViaduct.BankParapet (with end.Flight == null and end.RowStairs == false as read back from save) also leaves doorway clear.
            List<List<StructurePiece>> bankParapet = DvergrViaduct.BankParapet(farEnd, p => 56f, -up, new Vector2(0f, 1f), 0f, 270f);
            List<StructurePiece> bankPieces = bankParapet.SelectMany(s => s).ToList();
            Assert.DoesNotContain(bankPieces, p => p.Prefab == DvergrViaduct.Arch);
            Assert.DoesNotContain(bankPieces, p => Mathf.Abs(p.Position.z - edge.y) < StairWidth.TwoStairsMetres / 2f + 0.1f && p.Position.y >= deckY - 0.1f);
        }
        finally
        {
            StairStructures.Reset();
            registry.Clear();
        }
    }

    /// <summary>Standalone Mistlands black marble staircases (road top/foot entrances, hillside-backed rows, and 180-degree
    /// switchbacks) use the stepped black marble parapet without blocking road entrances, with buried hillside parapets omitted,
    /// and without overhanging into a switchback's lower flight.</summary>
    [Fact]
    public void StandaloneBlackMarbleStaircaseParapetsLeaveEntrancesOpenAndClearHillsideAndSwitchbacks()
    {
        // Straight 4 m flight with top floor landing onto a flat plateau at z >= 8 (surface 44), backed on the east hillside (x >= 2)
        // by terrain rising to y = 50, open drop on the west (x < -2, y = 34).
        var headings = new[] { 0f, 0f, 0f, 0f, 0f };
        var kinds = new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing };
        float Ground(int x, int z) => x >= 2 ? 50f : z >= 8 ? 44f : z <= 0 ? 40f : 34f;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, headings, StairKit.BlackMarble, (x, z) => Ground((int)x, (int)z), kinds, StairWidth.TwoStairsMetres);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 10f), plan.Width, plan, StairKit.BlackMarble);
        List<StructurePiece> dressed = StairKit.BlackMarble.Dress(run, (x, z) => Ground((int)x, (int)z), Ground, weathered: false);
        Assert.NotEmpty(dressed);
        Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Post || p.Prefab.StartsWith("wood_", StringComparison.Ordinal));
        // West (drop) side of the flight gets parapet blocks; road top mouth (z ~ 10.5, |x| < 1.9) stays completely open.
        Assert.Contains(dressed, p => p.Prefab == StairRailing.ParapetPrefab && p.Position.x < -2.2f && p.Position.z < 8f);
        // The top floor sits flush: the plateau level with it on the west and past it, the hillside over it on the east, nothing
        // to fall off: no parapet along it.
        Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Beam && p.Position.x < -2.2f && p.Position.z > 8f);
        Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Beam && Mathf.Abs(p.Position.z - 10.5f) < 0.6f && Mathf.Abs(p.Position.x) < 1.9f && p.Position.y >= 44f);
        // Buried hillside parapets wholly inside the east rock bank (x >= 2.2, y <= 48) are omitted by BuriedPieces.Omit.
        Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Beam && p.Position.x > 2.2f && p.Position.y < 44.5f);
    }

    /// <summary>
    /// Cliff-hugging 4 m black marble staircase on stepped <see cref="StairSupport.Cornice"/> (<c>blackmarble_out_1</c>)
    /// supports (as at (4430, 6325) on a test world): <see cref="StairRailing.Lay"/> lays ONLY the parapet railing on the
    /// stair/floor edge and NEVER drops vertical <c>blackmarble_2x2x2</c> courses into the cornice zone below the walking
    /// pieces, keeping every cornice exposed while every parapet piece still holds at or above
    /// <see cref="DvergrViaduct.HoldMargin"/> in <see cref="SupportGraph"/>.
    /// </summary>
    [Fact]
    public void CliffHuggingBlackMarbleCorniceStairKeepsCornicesExposedAndParapetHeld()
    {
        // Steep 2:1 Mistlands cliff rising east (+x): uphill edge (x = +2) meets the cliff face while the downhill
        // edge (x = -2) hangs 8 m over the drop, so StairSupport lays stepped blackmarble_out_1 cornices into the cliff.
        float GroundF(float x, float z) => 40f + 0.5f * z + 2f * (x - 2f);
        float Ground(int x, int z) => GroundF(x, z);
        var headings = new[] { 0f, 0f, 0f, 0f, 0f };
        var kinds = new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing };
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, headings, StairKit.BlackMarble, GroundF, kinds, StairWidth.TwoStairsMetres);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 10f), plan.Width, plan, StairKit.BlackMarble);

        List<StructurePiece> dressed = StairKit.BlackMarble.Dress(run, GroundF, Ground, weathered: false);
        Assert.NotEmpty(dressed);
        // StairSupport laid stepped blackmarble_out_1 cornices under the cliff-hugging flight.
        List<StructurePiece> cornices = dressed.FindAll(p => p.Kind == StructurePieceKind.StairSupport && p.Prefab == "blackmarble_out_1");
        Assert.NotEmpty(cornices);
        // Zero 2x2x2 parapet wall courses anywhere on the staircase — every cornice stays exposed.
        Assert.DoesNotContain(dressed, p => p.Prefab == StairRailing.ParapetCoursePrefab);
        // Downhill parapet slopes, caps, and floor blocks survive HoldParapet and sit flush at/above each walked piece's underside.
        List<StructurePiece> railing = dressed.FindAll(p => p.Kind == StructurePieceKind.Beam);
        Assert.Contains(railing, p => p.Prefab == StairRailing.ParapetPrefab && p.Position.x < -2.2f);
        Assert.Contains(railing, p => p.Prefab == StairRailing.ParapetCapPrefab && p.Position.x < -2.2f);
        Assert.Contains(railing, p => p.Prefab == StairRailing.ParapetHalfCoursePrefab && p.Position.x < -2.2f);
        // No parapet piece overlaps any cornice's vertical zone below its step/floor underside.
        foreach (StructurePiece r in railing)
        {
            float rBottom = r.Position.y - DvergrViaduct.Extents(r.Prefab).y;
            float rZ = r.Position.z;
            int stepIdx = Mathf.Clamp(Mathf.FloorToInt(rZ / StairLayout.PieceRun), 0, 4);
            float underside = stepIdx < 4 ? 40f + stepIdx : 43f; // landing surface 44 -> underside 43
            Assert.True(rBottom >= underside - 0.05f,
                FormattableString.Invariant($"parapet {r.Prefab} at {r.Position} (bottom {rBottom:F2}) intrudes below underside {underside:F2} into cornice zone"));
        }
        // Every piece in the dressed staircase holds in SupportGraph with zero falling pieces and every parapet >= HoldMargin.
        List<ViaductSupport.Held> held = StairSupport.Holding(dressed, Ground);
        Assert.DoesNotContain(held, h => h.Falls);
        foreach (ViaductSupport.Held h in held.Where(h => h.Piece.Kind == StructurePieceKind.Beam))
            Assert.True(h.Share >= DvergrViaduct.HoldMargin,
                FormattableString.Invariant($"parapet {h.Piece.Prefab} at {h.Piece.Position} share {h.Share:F2} < {DvergrViaduct.HoldMargin:F2}"));

        // Weathering drops top-only parapet pieces cleanly without leaving anything falling.
        List<StructurePiece> weathered = StairKit.BlackMarble.Dress(run, GroundF, Ground, weathered: true);
        Assert.DoesNotContain(StairSupport.Holding(weathered, Ground), h => h.Falls);
    }

    /// <summary>
    /// Tall free-standing 4 m black marble staircase walled straight down by <see cref="StairSupport"/>:
    /// <see cref="StairRailing.Lay"/> lays zero <c>blackmarble_2x2x2</c> vertical courses, and every parapet slope/cap/block
    /// holds at or above <see cref="DvergrViaduct.HoldMargin"/> resting on the walked pieces and <see cref="StairSupport"/>'s walls.
    /// </summary>
    [Fact]
    public void TallFreeStandingWalledBlackMarbleStairHoldsParapetWithoutVerticalParapetWall()
    {
        float GroundF(float x, float z) => 34f;
        float Ground(int x, int z) => 34f;
        var headings = new[] { 0f, 0f, 0f, 0f };
        var kinds = new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing, StairPieceKind.Landing };
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, headings, StairKit.BlackMarble, GroundF, kinds, StairWidth.TwoStairsMetres);
        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 8f), plan.Width, plan, StairKit.BlackMarble);

        List<StructurePiece> dressed = StairKit.BlackMarble.Dress(run, GroundF, Ground, weathered: false);
        Assert.NotEmpty(dressed);
        // StairSupport walled the free-standing staircase straight down in 2x1x1/1x1 blocks.
        Assert.Contains(dressed, p => p.Kind == StructurePieceKind.StairSupport && p.Prefab == "blackmarble_2x1x1");
        // Zero 2x2x2 parapet wall courses.
        Assert.DoesNotContain(dressed, p => p.Prefab == StairRailing.ParapetCoursePrefab);
        // Parapet slopes on both sides of stairs and parapet blocks on landing sides survive HoldParapet.
        List<StructurePiece> railing = dressed.FindAll(p => p.Kind == StructurePieceKind.Beam);
        Assert.Equal(4, railing.Count(p => p.Prefab == StairRailing.ParapetPrefab));
        Assert.Contains(railing, p => p.Prefab == StairRailing.ParapetHalfCoursePrefab && Mathf.Abs(p.Position.y - 42.5f) < 0.05f);
        // No parapet piece extends below y = 40 (lowest stair underside).
        Assert.DoesNotContain(railing, p => p.Position.y - DvergrViaduct.Extents(p.Prefab).y < 40f - 0.01f);
        List<ViaductSupport.Held> held = StairSupport.Holding(dressed, Ground);
        Assert.DoesNotContain(held, h => h.Falls);
        foreach (ViaductSupport.Held h in held.Where(h => h.Piece.Kind == StructurePieceKind.Beam))
            Assert.True(h.Share >= DvergrViaduct.HoldMargin,
                FormattableString.Invariant($"parapet {h.Piece.Prefab} at {h.Piece.Position} share {h.Share:F2}"));
    }

    private static float Apart(float a, float b) => Mathf.Abs(StairLayout.Wrap(a - b + 180f) - 180f);

    private static string Say(IEnumerable<StructurePiece> pieces) =>
        string.Join("; ", pieces.Select(p => FormattableString.Invariant($"{p.Prefab} ({p.Position.x:F3}, {p.Position.y:F3}, {p.Position.z:F3}) yaw {p.YawDegrees:F0}")));
}
