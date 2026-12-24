using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The wooden kits' shared rules at a recorded crossing, which the stone kit fills too. Pure logic; the game places the
/// planned pieces later. The kits themselves are the railed kits (<see cref="RailedKit"/>, every biome but the Mistlands),
/// the stone kit (<see cref="StoneBay"/>, from the Black Forest on) and the Dvergr wood kit (<see cref="DvergrWoodBridge"/>);
/// <see cref="BridgeStructures.KitFor"/> chooses.
///
/// A wooden bridge is a row of stations every <see cref="DeckSpan"/> metres from
/// bank to bank. THE DECK IS LEVEL: a wood_floor is placed by the vanilla
/// hammer at Quaternion.Euler(0, yaw, 0) -- yaw only, and the snap path
/// moves the ghost, never turns it -- so a pitched plate is one no player
/// could ever put back. The deck therefore sits at ONE height, the higher
/// bank's (both ends already lifted to the water plus a freeboard), and the
/// drop to the lower bank is walked off by that end's stair run, which is
/// a deck flight off its end (StructureEnds.ShortFlight, a staircase). Ruin is
/// deterministic per (crossing, world seed) (<see cref="Ruin"/>) and one
/// profile for every kit (<see cref="BridgeRuin"/>), and a navigation gap over
/// a river or other water a ship sails (<see cref="NavigationChannel"/>) is always left open so boats still pass. A ford gets no pieces unless it is
/// spanned: a low footbridge (<see cref="SpanDeckHeight"/>).
/// </summary>
public static partial class BridgeLayout
{
    // Vanilla wood pieces; geometry as measured in-game.
    public const string PostPrefab = "wood_pole2";   // 2 m pole, origin at its centre
    public const string BeamPrefab = "wood_beam";    // 2 m beam along its local x
    public const string DeckPrefab = "wood_floor";   // 2 x 2 m plate, walking surface at its origin
    public const string StairPrefab = "wood_stair";  // 2 m run, 1 m rise, origin at the foot, rises toward local -z
    public const string DebrisPrefab = "wood_pole2";

    public const float DeckSpan = 2f;         // one deck plate, measured ALONG the deck (slope distance)
    public const float PostSegment = 2f;      // vertical metres per pole
    public const float LaneOffset = 1f;       // the two lanes' centres, either side of the crossing line
    public const float DeckHalfWidth = 2f;    // two 2 m plates side by side: a 4 m deck, the road's width
    /// <summary>The end stairs' width: their two lanes, 4 m (the end cuts and the parapets beside them).</summary>
    public const float EndStairsWidth = 2f * DeckHalfWidth;
    public const float StairRise = StairLayout.PieceRise;   // read only by the offline maps exporters (tools gw*-overlay Program.cs)
    public const float StairHalfRun = StairLayout.PieceRun / 2f;     // origin at the foot: its LOW snaps are this far OUTWARD

    /// <summary>Bumped whenever the emitted geometry changes shape. Persisted
    /// with the spawned-zone record, so a world built by an older layout is
    /// recognised on load and its pieces are replaced rather than mixed with
    /// new ones (see RoadNetworkPersistence.ReadBridgeZones).
    ///
    /// <para>4: the navigation gap narrowed from 20 m to 16 m, which moves the
    /// emitted shape of every bridge over a sailable channel, and free spans
    /// changed it again for narrow ones. Without this bump a world explored
    /// partly under layout 3 would carry both gap widths side by side.</para>
    ///
    /// <para>5: a Mistlands crossing whose deck stands 6 m or more over the
    /// ground or water is a Dvergr viaduct (<see cref="DvergrViaduct"/>), not
    /// a wooden bridge. A world explored partly under layout 4 keeps the wooden
    /// pieces it has; only zones without pieces get the viaduct's.</para>
    ///
    /// <para>6: a viaduct's deck height and end stairs come from the road's arrival (<see cref="StructureEnds"/>),
    /// its navigation bay is two vanilla bays wide, and its ruin is calibrated on the vanilla viaduct. A world explored
    /// partly under layout 5 keeps the pieces it has.</para>
    ///
    /// <para>7: a viaduct's ruin halfway back toward layout 5's, every piece damaged like vanilla's locations, and
    /// its ends met by the road as a stretch of road the structure replaces (StructureEnds). A world explored partly under
    /// layout 6 keeps the pieces it has.</para>
    ///
    /// <para>8: a Mistlands bridge under the viaduct floor is built from the Dvergr harbour pier's wooden
    /// pieces (<see cref="DvergrWoodBridge"/>), not the plain wooden kit. A world explored partly under layout 7 keeps the
    /// pieces it has.</para>
    ///
    /// <para>9: the Dvergr wood kit on the pieces' measured sizes (planks and stringers 0.8 m
    /// deep, piles centred), damaged like the vanilla harbour, on the Mistlands' ford spans
    /// too, its stair posts in the Dvergr pile, and no lanterns (the harbour's hang from its buildings). A world
    /// explored partly under layout 8 keeps the pieces it has.</para>
    ///
    /// <para>10: both Dvergr kits checked against the vanilla prefabs: the
    /// Dvergr wood stringers 0.3 m up into the planks as the harbour's, the viaduct's piece sizes measured, a piece's roll
    /// spawned; and the first flair. A world explored partly under layout 9 keeps the pieces it has.</para>
    ///
    /// <para>11: a Meadows, Black Forest, Swamp or Plains bridge whose columns stand within the wood support ceiling is built
    /// in one of the railed wooden kits (<see cref="RailedKit"/>), half and half. A crossing saved with its kit keeps it, and a world explored
    /// partly under layout 10 keeps the pieces it has.</para>
    ///
    /// <para>12: every bridge and every ford's span outside the Mistlands is built in a railed wooden kit: the plain wooden
    /// kit is gone. A free span's railed deck is carried bank to bank, and a station whose column would stand over the wood
    /// support ceiling has none. A railed kit's navigation gap is whole bays of its own grid. A world explored partly under
    /// layout 11 keeps the pieces it has.</para>
    ///
    /// <para>13: a bridge or a ford's span outside the Meadows and the Mistlands that the stone kit fits
    /// (<see cref="StoneFits"/>) may be built in it, at even odds with the railed kits. A crossing saved with its kit keeps it,
    /// and a world explored partly under layout 12 keeps the pieces it has.</para>
    ///
    /// <para>14: about half the viaducts stand a step or two over their banks (<see cref="DvergrViaduct.RaisedSteps"/>), and a
    /// river viaduct's deck runs on past each bay pier (<see cref="DvergrViaduct.BayDeckReach"/>). A viaduct whose ends an
    /// earlier layout recorded is built to them, at grade and within a metre of each bank, and a world explored partly
    /// under layout 13 keeps the pieces it has.</para>
    ///
    /// <para>15: every viaduct piece holds by the game's support rule (<see cref="DvergrViaduct.HoldMargin"/>; a river
    /// viaduct in game dropped its deck): its bays 8 m where 16 m ones leave the deck out of reach, a navigation bay's middle
    /// walked on iron where its black marble course would not hold, an ornament the rule leaves hanging not laid (never a
    /// piece anyone walks on), the piers' iron screens never ruined, the bays judged under the deck as raised, and no
    /// viaduct on piers over 22 m (it was 26). A world explored partly under layout 14 keeps the pieces it has.</para>
    ///
    /// <para>16: a viaduct's end stairs railed on both sides in a stepped black marble parapet, a blackmarble_base_1 a step
    /// capped by a blackmarble_1x1, on black marble down to the ground where the stairs' edge has nothing under it, by the
    /// staircases' railing rules (since removed: its ways off are deck flights; <see cref="StairRailing.LayBankParapet"/> rails its bank, after a hand-built example); and a viaduct's
    /// bays the widest of 16, 14 and 12 m that carry the deck (<see cref="DvergrViaduct.BaySpacings"/>; never so close that
    /// two piers' tops overlap, past that the middle of a bay walked on iron; a river viaduct in game). A world explored
    /// partly under layout 15 keeps the pieces it has.</para>
    /// The one owner of the saved network (docs/OWNERS.md).
    /// </summary>
    public const int LayoutVersion = 16;
    public const float DeckFreeboard = 0.5f;  // deck at least this far above the water
    /// <summary>How far under the walking surface a wooden deck's beams reach, and as far again their depth
    /// (<see cref="DeckDepth"/>).</summary>
    public const float BeamBelowDeck = 0.13f;

    // The base curve of the one ruin profile (BridgeRuin): survival falls from BankSurvival at the banks to MidSurvival at
    // mid-span; a column outlives the deck by PierPersistence, and a fallen one leaves a stub or debris by StubChance /
    // DebrisChance.
    public const float BankSurvival = 0.85f;
    public const float MidSurvival = 0.4f;
    public const float PierPersistence = 0.85f;
    public const float StubChance = 0.5f;
    public const float DebrisChance = 0.5f;
    /// <summary>The health range <see cref="Ruin.Health"/> draws a piece's from before the ruin wears it as a location's
    /// (<see cref="Ruin.ApplyLocationDamage"/>); the complete plan keeps it.</summary>
    public const float RuinHealthMin = 0.05f;
    public const float RuinHealthMax = 0.70f;

    /// <summary>The base curve's survival at a point of a span: <see cref="BankSurvival"/> at the banks, falling to
    /// <see cref="MidSurvival"/> at mid-span. <paramref name="midCloseness"/> is 0 at a bank and 1 at mid-span. Each part
    /// takes its share of the losses this leaves (<see cref="RuinProfile.Survives"/>). The one owner of weathering and ruin of stairs and bridges (docs/OWNERS.md).</summary>
    public static float SpanSurvival(float midCloseness) => BridgeRuin.Span(midCloseness);

    /// <summary>A column's survival where the base curve's is <paramref name="survival"/>: columns outlive the deck.</summary>
    public static float PierSurvival(float survival) => BridgeRuin.Pier(survival);

    /// <summary>The health a vanilla location's piece is placed with, as a fraction of its prefab's: ZoneSystem.SpawnLocation
    /// sets WearNTear.m_randomInitialDamage for a location with Location.m_applyRandomDamage (the Mistlands viaducts and
    /// harbours have it), and WearNTear.Awake then puts every piece at Random.Range(0.1, 0.6) of its health (decompiled
    /// game, WearNTear.cs 322-325, ZoneSystem.cs ~2828). Read on a Mistlands_Harbour1 in
    /// game (cli_piece_health on 40 pieces): 10-57 %, median 35 %.</summary>
    public const float LocationDamageMin = 0.1f, LocationDamageMax = 0.6f;

    /// <summary>A piece's location-wear health for a <paramref name="roll"/> in [0, 1): <see cref="LocationDamageMin"/> to
    /// <see cref="LocationDamageMax"/>. The one owner of weathering and ruin of stairs and bridges (docs/OWNERS.md).</summary>
    public static float LocationHealth(float roll) => LocationDamageMin + roll * (LocationDamageMax - LocationDamageMin);

    /// <summary>
    /// How a bridge ruins: one profile for every kit (<see cref="BridgeRuin"/>), by the part a piece is, not by the kit. The
    /// rolls are <see cref="Ruin"/>'s, keyed by what they decide; the profile only says the rates.
    ///
    /// <para>The base curve is <see cref="Span"/> (15 % lost at a bank, 60 % at mid-span, 37.5 % on average), and each part
    /// takes a share of its losses (<see cref="Survives"/>). The shares are read off the vanilla Mistlands_Viaduct1 (24
    /// modules), which vanilla ruins: 3 of 48 iron floors missing (6 %), 21 of 69 deck course blocks (30 %), 21 of 46 arches
    /// (46 %), and one whole module open, a 2 m gap a player jumps.</para>
    /// </summary>
    public sealed class RuinProfile
    {
        /// <summary>The base curve's survival at a bank and at mid-span (<see cref="Span"/>).</summary>
        public readonly float BankSurvival, MidSurvival;
        /// <summary>How much a column outlives the base curve (<see cref="Pier"/>).</summary>
        public readonly float PierPersistence;
        /// <summary>Where a column fell, the chance it leaves a stub, else a piece of debris on the bed.</summary>
        public readonly float StubChance, DebrisChance;
        /// <summary>The deck: planks, floors, iron.</summary>
        public readonly float DeckShare;
        /// <summary>The railing and the courses along the deck's edges.</summary>
        public readonly float CourseShare;
        /// <summary>What stands under the deck between its columns or piers: arches, braces.</summary>
        public readonly float SupportShare;
        /// <summary>A whole bay open from side to side; never two running, so every gap is one a player jumps.</summary>
        public readonly float HoleShare;

        public RuinProfile(float bankSurvival, float midSurvival, float pierPersistence, float stubChance, float debrisChance,
            float deckShare, float courseShare, float supportShare, float holeShare)
        {
            BankSurvival = bankSurvival; MidSurvival = midSurvival; PierPersistence = pierPersistence;
            StubChance = stubChance; DebrisChance = debrisChance;
            DeckShare = deckShare; CourseShare = courseShare; SupportShare = supportShare; HoleShare = holeShare;
        }

        /// <summary>The base curve's survival at a point of a span, 0 at a bank, 1 at mid-span.</summary>
        public float Span(float midCloseness) => Mathf.Lerp(BankSurvival, MidSurvival, midCloseness);
        /// <summary>A column's survival where the base curve's is <paramref name="survival"/>.</summary>
        public float Pier(float survival) => survival + (1f - survival) * PierPersistence;
        /// <summary>A part's survival where the base curve's is <paramref name="spanSurvival"/>, at its
        /// <paramref name="share"/> of the losses.</summary>
        public static float Survives(float spanSurvival, float share) => 1f - (1f - spanSurvival) * share;
    }

    // Too many missing blocks looked wrong on an 80 m viaduct, so the course and support shares are halfway between a light
    // ruin (course 0.15, about 4 % gone; arches 0.5, about 19 %; no whole module open) and a heavy one (course 0.8, 30 %;
    // arches 1.2, 45 %; holes 0.1). The deck was the same in both.
    /// <summary>
    /// The ruin every kit gets: the deck about 6 % gone on average (vanilla's viaduct 6 %), the railing and edge courses
    /// about 17 %, the supports under the deck about 32 %, and about 2 % of bays open whole, never two running. The ends,
    /// their stairs and footing and the bank bays always stand; a fallen column leaves a stub or debris; every piece left is
    /// worn as a vanilla location's (<see cref="LocationDamageMin"/> to <see cref="LocationDamageMax"/>,
    /// <see cref="Ruin.ApplyLocationDamage"/>), and every piece left rests on a neighbour's snap points: where the rolls would
    /// leave one with none, a neighbour is put back rather than the piece dropped. A kit departs from it only where it says
    /// why.
    /// </summary>
    public static readonly RuinProfile BridgeRuin = new(BankSurvival, MidSurvival, PierPersistence, StubChance, DebrisChance,
        deckShare: 0.15f, courseShare: 0.45f, supportShare: 0.85f, holeShare: 0.05f);

    /// <summary>
    /// A bridge no wider than this spans bank to bank with NO piers in the
    /// water: two abutments and a deck between them.
    ///
    /// <para>16 m is what a wooden deck holds up unsupported, and it is
    /// arithmetic from the same rule as the pier ceiling. Wood loses 0.2 of
    /// its support per metre sideways against 0.125 downward, so a 2 m
    /// wood_beam chain keeps 58% per beam and a cantilever dies 8 m out; a
    /// deck anchored at BOTH ends gets the average of its two support points
    /// whenever they are more than 100 degrees apart, which doubles it. 16 m
    /// holds with the weakest piece at 11.3 against a minimum of 10, and 20 m
    /// falls.</para>
    ///
    /// <para>This is a ceiling for the generator, not a rule for the player:
    /// players get better materials that span further, and can fill a gap
    /// themselves if they want to. So nothing here validates what a player may
    /// build across a gap, and nothing should start to.</para>
    ///
    /// <para>The navigation gap over a river or deep water (<see cref="Ships.NavigationGapWidth"/>,
    /// a longship's hull, or its yard at the yard's height, and room to line up)
    /// stays within it. A free-spanned
    /// bridge needs no navigation gap at all -- there is nothing standing in
    /// the water to open.</para>
    /// </summary>
    public const float FreeSpanMaxWidth = 16f;
    /// <summary>Clearance kept each side of the navigation gap: no piece stands closer to it.</summary>
    public const float FairwayClearance = 1f;

    /// <summary>A crossing shares a site only when its banks lie within this
    /// distance of the site's: a lane is 2 m wide, so anything further off
    /// would leave a road pointing at water. Crossings that were snapped onto
    /// a site (RoadNetworkGenerator) have identical banks.</summary>
    public const float SameSiteRadius = 0.5f;

    /// <summary>One bridge per site: crossings with the same banks share the
    /// first one's plan.</summary>
    public static List<RoadCrossing> DistinctSites(IEnumerable<RoadCrossing> crossings)
    {
        List<RoadCrossing> sites = new();
        foreach (RoadCrossing c in crossings)
        {
            bool shared = false;
            foreach (RoadCrossing s in sites)
            {
                if (RoadCrossing.SameBanks(s, c, SameSiteRadius))
                {
                    shared = true;
                    break;
                }
            }
            if (!shared)
                sites.Add(c);
        }
        return sites;
    }

    /// <summary>
    /// Whether this crossing spans bank to bank with nothing in the channel:
    /// short enough for the kit to hold up, over water that cannot carry a
    /// pier at the height this deck wants.
    ///
    /// <para>"Deep water" here means water that cannot support the bridge's
    /// piers at the level the bridge wants to build at. It is the principled
    /// definition, and it makes
    /// the free span the escape hatch for the pier ceiling rather than a
    /// second, unrelated rule - a crossing is spanned exactly when it is short
    /// enough to span and a pier there could not stand.</para>
    ///
    /// <para>Two definitions were tried and rejected. An absolute depth
    /// (deeper than a ford may wade, 0.8 m) is very nearly a tautology: a
    /// crossing under 16 m wide is a BRIDGE rather than a ford precisely
    /// because the water is deeper than that, so the test discriminated almost
    /// nothing and every short bridge lost its piers. A sailable fairway is
    /// the opposite problem - on one measured world the two narrowest bridges were 20 m over
    /// water with no fairway at all, too deep to wade and not deep enough to
    /// sail, and a fairway test misses every channel like them.</para>
    ///
    /// <para>There is a SECOND way a channel refuses a pier, and it is the
    /// commoner one: over water a ship sails the boat lane covers the whole crossing, so there is
    /// nowhere a pier is allowed to stand. A 14 m bridge over a 14 m fairway
    /// is 100% navigation gap, and before this rule the generator emitted a
    /// bridge with no deck and no piers - two stair runs with open water
    /// between them. Both cases are "the channel cannot take a pier"; only the
    /// reason differs.</para>
    ///
    /// <para>Case (a) fires rarely by design: at 16 m the channel has to be
    /// deeper than the ceiling for a pier to fail, which is a slot canyon. If
    /// short deep crossings should be spanned more eagerly than that, this
    /// predicate is the one place to say so.</para>
    ///
    /// <para>It composes with the trim because a crossing this narrow is
    /// exempt from it: the trim never lowers the deck back under the ceiling,
    /// so a pier that could not stand still cannot, and the span is what gets
    /// built instead.</para>
    /// The one owner of bridge and viaduct structure (docs/OWNERS.md).
    /// </summary>
    public static bool IsFreeSpan(RoadCrossing crossing, WorldGenerator world)
    {
        if (crossing == null || world == null) return false;
        if (crossing.Kind != CrossingKind.Bridge) return false;
        if (crossing.Width > FreeSpanMaxWidth) return false;

        // (a) A pier could not stand at the height this deck wants.
        if (PierHeight(crossing, world) > RoadConstants.MaxBridgePierHeight)
            return true;

        // (b) The boat lane covers the whole crossing, so there is nowhere a
        //     pier is ALLOWED to stand. Measured: a 14 m bridge over a 14 m
        //     fairway has 100% of its length inside the gap, and without this
        //     the generator emits a bridge with no deck and no piers at all --
        //     two stair runs and open water between them. That is a silent
        //     defect this rule now catches rather than causes.
        return NavigationGap(crossing, world) is ShipWay way
            && way.PierWidth + FairwayClearance * 2f >= crossing.Width;
    }

    /// <summary>The lowest a deck stands over water at <paramref name="waterLevel"/>: the water plus
    /// <see cref="DeckFreeboard"/>, and a step (<see cref="StairLayout.PieceRise"/>) over the floor every road on land is built up to
    /// (RoadWater.DryFloor), so a low deck's end can take a step down to the road
    /// (StructureEnds.OverTheFloor).</summary>
    public static float MinDeck(float waterLevel) => Mathf.Max(waterLevel + DeckFreeboard, RoadWater.DryFloor + StairLayout.PieceRise);

    /// <summary>Deck height where it meets each bank: the bank's ground before roads (RoadNetworkGenerator.GroundBeforeRoads),
    /// lifted to <see cref="MinDeck"/> where the ground is lower.</summary>
    public static (float from, float to) DeckEndHeights(RoadCrossing crossing, WorldGenerator world)
    {
        float minDeck = MinDeck(crossing.WaterLevel);
        return (Mathf.Max(RoadNetworkGenerator.GroundBeforeRoads(crossing.FromBank.x, crossing.FromBank.y, world), minDeck),
                Mathf.Max(RoadNetworkGenerator.GroundBeforeRoads(crossing.ToBank.x, crossing.ToBank.y, world), minDeck));
    }

    // ------------------------------------------------------------ geometry

    /// <summary>
    /// The deck's single height: the higher of the two bank deck heights.
    /// DeckEndHeights has already lifted both to the water plus a freeboard,
    /// so the deck clears the water by construction, and the lower bank's
    /// stair run walks off the difference.
    /// The one owner of bridge and viaduct structure (docs/OWNERS.md).
    /// </summary>
    public static float DeckHeight(RoadCrossing crossing, WorldGenerator world)
    {
        (float from, float to) = DeckEndHeights(crossing, world);
        return Mathf.Max(from, to);
    }

    /// <summary>
    /// How far the structure stands above the channel bed: deck height minus
    /// the lowest terrain between the banks. This is the quantity that decides
    /// whether vanilla structural support can reach the deck, and it is NOT
    /// the water depth - a
    /// bridge over a 2.3 m deep channel can stand 12 m tall when its banks are
    /// high. Meaningful for bridges; a ford has no piers.
    /// </summary>
    public static float PierHeight(RoadCrossing crossing, WorldGenerator world) =>
        DeckHeight(crossing, world) - crossing.RiverbedHeight;

    /// <summary>How much bank the stairs have to absorb: the fall from the
    /// deck to each bank. Reported by the diagnostic; the deck itself is
    /// level, so this is a property of the CROSSING, not of the deck.</summary>
    public static (float from, float to) BankDrop(RoadCrossing crossing, WorldGenerator world)
    {
        (float from, float to) = DeckEndHeights(crossing, world);
        float deck = Mathf.Max(from, to);
        return (deck - from, deck - to);
    }

    /// <summary>
    /// Horizontal distance between stations. The deck is level, so a plate
    /// spans exactly its own length and its corners land on its neighbours'.
    /// (A pitched deck would need DeckSpan * cos(theta) here -- and would not
    /// be repairable at all, since the hammer cannot pitch a floor.)
    /// </summary>
    public static float StationSpacing() => DeckSpan;

    /// <summary>Whole spans that fit in the width, at least one. The epsilon
    /// keeps a width that IS a whole number of spans from losing one to float
    /// error.</summary>
    public static int Bays(float width) =>
        Mathf.Max(1, Mathf.FloorToInt(width / StationSpacing() + 1e-3f));

    /// <summary>The horizontal length actually built: whole spans only, and
    /// never longer than the crossing the pathfinder accepted.</summary>
    public static float BuiltLength(float width) => Bays(width) * StationSpacing();

    /// <summary>Where the stations stand, measured horizontally along the
    /// crossing from the near bank. The remainder past the last station is
    /// under one stair run by construction; the far stair, anchored at that
    /// station, crosses it in its first step.</summary>
    internal static float[] StationsAlong(float width)
    {
        int bays = Bays(width);
        float d = StationSpacing();
        float[] alongs = new float[bays + 1];
        for (int i = 0; i <= bays; i++)
            alongs[i] = i * d;
        return alongs;
    }

    /// <summary>Whether a point this far along the crossing lies in the ship's way through the deck: the deck's gap
    /// (<see cref="ShipWay.DeckWidth"/>) and the <see cref="FairwayClearance"/> each side of it, which every kit's open bays
    /// hold. Not ruin -- the diagnostic reports the two separately.</summary>
    public static bool InNavigationGap(RoadCrossing crossing, WorldGenerator world, float along) =>
        InNavigationGap(NavigationGap(crossing, world), along);

    /// <summary><see cref="InNavigationGap(RoadCrossing, WorldGenerator, float)"/> with the
    /// crossing's <see cref="NavigationGap"/> already found (null: no gap): within the deck's gap
    /// and the <see cref="FairwayClearance"/> each side of it. None under a deck the ship passes under.</summary>
    public static bool InNavigationGap(ShipWay? way, float along) =>
        way is ShipWay w && w.DeckWidth > 0f && FloatBits.Abs(along - w.Centre) <= w.DeckWidth * 0.5f + FairwayClearance;

    /// <summary>Whether a point this far along the crossing lies in the way kept free of piers
    /// (<see cref="ShipWay.PierWidth"/>) and the <see cref="FairwayClearance"/> each side of it.</summary>
    public static bool InPierOpening(ShipWay? way, float along) =>
        way is ShipWay w && FloatBits.Abs(along - w.Centre) <= w.PierWidth * 0.5f + FairwayClearance;

    /// <summary>
    /// The bays a kit leaves open over the ship's way, on any grid: of <paramref name="openings"/>, the clear runs between the
    /// kit's supports (metres along the deck from its near end, near first, each from one support's face to the next's; two
    /// in a row share the support between them), the first and how many in a row are left open; null where no run of them
    /// holds the way. The fewest openings in a row that hold the way where it lies (<see cref="HoldsTheWay"/>: the way kept
    /// free of piers, <see cref="ShipWay.PierWidth"/>, which the deck's gap is within, and the <see cref="FairwayClearance"/>
    /// each side of its centre between the run's two supports, less what reaches <paramref name="reach"/> past each) and that the kit's own ship passes where
    /// <paramref name="passes"/> asks it (the stone kit's half arches at every height, <see cref="StoneGapHoldsShip"/>); of
    /// those, never a run with a bank's opening (the first or the last) where one between them holds, and the run nearest the
    /// way's centre. The one owner of how a kit's grid covers the ship's way: the way is the crossing's
    /// (<see cref="NavigationChannel"/>), the grid the kit's: equal bays fixed from the deck's near end (the railed kits, the
    /// Dvergr wood bridge: <see cref="OpenBays(ShipWay, float, int, float)"/>), the stone kit's piers and arch openings
    /// (<see cref="StoneNavigationBays"/>), or a grid hung on the way (the Dvergr viaduct:
    /// <see cref="OpenBays(ShipWay, float, float)"/>).
    /// </summary>
    public static (int first, int count)? OpenBays(ShipWay way, IReadOnlyList<(float from, float to)> openings, float reach,
        System.Func<float, float, bool>? passes = null)
    {
        int n = openings.Count;
        for (int count = 1; count <= n; count++)
        {
            int best = -1;
            float bestOff = float.MaxValue;
            bool bestMiddle = false;
            for (int a = 0; a + count <= n; a++)
            {
                float from = openings[a].from, to = openings[a + count - 1].to;
                if (!HoldsTheWay(way, from, to, reach) || (passes != null && !passes(from, to))) continue;
                bool middle = a >= 1 && a + count <= n - 1;
                if (bestMiddle && !middle) continue;
                float off = FloatBits.Abs((from + to) * 0.5f - way.Centre);
                if (middle == bestMiddle && off >= bestOff) continue;
                best = a;
                bestOff = off;
                bestMiddle = middle;
            }
            if (best >= 0) return (best, count);
        }
        return null;
    }

    /// <summary>
    /// <see cref="OpenBays(ShipWay, IReadOnlyList{ValueTuple{float, float}}, float, System.Func{float, float, bool}?)"/> on a
    /// grid of <paramref name="bays"/> equal bays of <paramref name="bay"/> metres fixed from the deck's near end, the supports
    /// standing at their ends (the railed kits, the Dvergr wood bridge): the first and how many. Where no run of them holds the
    /// way, every bay (the most a deck opens).
    /// </summary>
    public static (int first, int count) OpenBays(ShipWay way, float bay, int bays, float reach)
    {
        var openings = new (float from, float to)[bays];
        for (int i = 0; i < bays; i++) openings[i] = (i * bay, (i + 1) * bay);
        return OpenBays(way, openings, reach) ?? (0, bays);
    }

    /// <summary>
    /// <see cref="OpenBays(ShipWay, IReadOnlyList{ValueTuple{float, float}}, float, System.Func{float, float, bool}?)"/> for a
    /// kit whose grid hangs on the ship's way (the Dvergr viaduct: its supports stand every bay out from the opening's two):
    /// the run nearest the way's centre on such a grid is the one centred on it, so it is the fewest whole bays of
    /// <paramref name="bay"/> metres that, centred, hold the way (<see cref="HoldsTheWay"/>, clear of what reaches
    /// <paramref name="reach"/> past the supports either side), centred. The supports either side of the opening, metres
    /// along the deck, near then far.
    /// </summary>
    public static (float near, float far) OpenBays(ShipWay way, float bay, float reach)
    {
        float half = bay * 0.5f;
        for (int count = 1; !HoldsTheWay(way, way.Centre - half, way.Centre + half, reach); half = ++count * bay * 0.5f) { }
        return (way.Centre - half, way.Centre + half);
    }

    /// <summary>Whether an opening from a support's face at <paramref name="from"/> to the next's at <paramref name="to"/>
    /// (metres along the deck) holds the ship's way where it lies: the way kept free of piers (<see cref="ShipWay.PierWidth"/>)
    /// and the <see cref="FairwayClearance"/> each side of its centre lie between the two supports, less what reaches
    /// <paramref name="reach"/> past each into the opening. Every kit's open bays are held to it by position
    /// (<see cref="OpenBays(ShipWay, IReadOnlyList{ValueTuple{float, float}}, float, System.Func{float, float, bool}?)"/>).</summary>
    public static bool HoldsTheWay(ShipWay way, float from, float to, float reach)
    {
        float lo = way.Centre - way.PierWidth * 0.5f - FairwayClearance, hi = way.Centre + way.PierWidth * 0.5f + FairwayClearance;
        return !(from + reach > lo) && !(to - reach < hi);
    }

    /// <summary>Where a ship's way under a bridge lies: its middle, metres along the crossing from
    /// the near bank, the deck missing over it (0 when the ship passes under the deck) and the way
    /// kept free of piers (<see cref="Ships.NavigationGapWidth"/>).</summary>
    public readonly struct ShipWay
    {
        public readonly float Centre, DeckWidth, PierWidth;

        public ShipWay(float centre, float deckWidth, float pierWidth)
        {
            Centre = centre;
            DeckWidth = deckWidth;
            PierWidth = pierWidth;
        }
    }

    /// <summary>A wooden deck from its walking surface to its underside, as the ship's way measures it: beams
    /// <see cref="BeamBelowDeck"/> under the surface and as deep again under that, deeper than the railed kits' stringers
    /// (<see cref="BeamTop"/> under it), so a ship that clears it clears them.</summary>
    public const float DeckDepth = 2f * BeamBelowDeck;

    /// <summary>The wooden deck's ship's way: <see cref="NavigationChannel"/> for its deck
    /// (<see cref="DeckHeight"/>, <see cref="DeckDepth"/>) and the railed kits' handrail over it.</summary>
    public static ShipWay? NavigationGap(RoadCrossing crossing, WorldGenerator world)
    {
        if (crossing == null || world == null || crossing.Kind != CrossingKind.Bridge) return null;
        float deck = DeckHeight(crossing, world);
        return NavigationChannel(crossing, world, deck - DeckDepth, deck, BridgeStructures.Kit.WoodRail);
    }

    /// <summary>Spacing of the pass along a crossing reading its river weight and its depth.</summary>
    private const float ChannelSampleSpacing = 1f;

    /// <summary>Whether water off a river a ship floats in gets a lane (<see cref="NavigationChannel"/>); always on in the
    /// game. As set (RoadRules.DeepWaterLanes, the network's record: RoadRules.OfNetwork): tests whose fixtures raise a deck by standing the water just under it, over ground above the sea
    /// (a game crossing's water is the sea level), and so model no water a ship sails. Those kit fixtures model structure: a
    /// deck raised by fake water that reaches no sea, which the game's deck rule (<see cref="DeckEndHeights"/>: the higher
    /// bank, or the water's freeboard) cannot give over dry ground; the game never turns the switch off.</summary>
    internal static bool DeepWaterLanes => RoadRules.OfNetwork.DeepWaterLanes;

    /// <summary>
    /// The ship's way under a bridge whose deck has its <paramref name="underside"/> and walking
    /// <paramref name="surface"/> at these heights, in <paramref name="kit"/>, whose structure stands
    /// <see cref="BridgeStructures.TopOverDeck"/> over the surface: where it lies along the crossing and how wide it
    /// is, or null when the bridge leaves no navigation gap. The one owner of whether and where every
    /// kit opens one: a river, as the world generator lays it (its river weight), and any other water a
    /// ship floats in for a ship's way across (a lake, a swamp pool, a sea inlet: the same depth and the
    /// same narrowest way as a river's), are sailed through. How wide, in the deck and between the piers, is <see cref="Ships.NavigationGapWidth"/> for
    /// the structure's heights over the water, from the deck's underside to its top, river or not: a deck high enough that the ship passes under it
    /// (<see cref="Ships.Clears"/>) is continuous, its piers still clear of the hull's way.
    ///
    /// <para><b>The river's part</b> of the crossing: sampled every metre, the longest run of samples
    /// that are both river (<see cref="RoadWater.River"/>) and water a ship floats in
    /// (<see cref="RoadCrossingDetector.FairwayMinDepth"/>). The weight alone is not enough: it can pass
    /// the river line over a bank the terrain lifted out of the water, and a gap there opens the deck
    /// over dry ground. A river part at least the narrowest way a ship asks (<see cref="Ships.NarrowestWay"/>)
    /// is where the gap goes.</para>
    ///
    /// <para><b>Deep water off a river:</b> where the crossing has no such river part, the longest run of samples
    /// a ship floats in (<see cref="RoadCrossingDetector.FairwayMinDepth"/>), river or not, at least
    /// <see cref="Ships.NarrowestWay"/> long. Narrower, or shallower, it crosses no water a ship sails: a
    /// continuous deck and piers.</para>
    ///
    /// <para><b>Where in it:</b> over the deepest water a ship's way wide: the window whose SHALLOWEST water is deepest, since a
    /// ship grounds on the shallowest water it crosses, not on the average; then the deeper on average;
    /// then the nearer the river's centreline (the weight's peak, where a bed carved evenly is
    /// deepest), or off a river the middle of the deep water. Depth is the water level over the ground the crossing measured its bed on
    /// (<see cref="RoadCrossingDetector.Ground"/>, the ground before roads). A run narrower than the ship's way centres the gap on
    /// it. Read from the world, which is fixed per seed, so a saved crossing needs nothing new.</para>
    /// </summary>
    public static ShipWay? NavigationChannel(RoadCrossing crossing, WorldGenerator world, float underside, float surface, BridgeStructures.Kit kit)
    {
        if (crossing == null || world == null || crossing.Kind != CrossingKind.Bridge || crossing.Width <= 0f)
            return null;
        float structureTop = surface + BridgeStructures.TopOverDeck(kit);
        var (deckWidth, shipWay) = Ships.NavigationGapWidth(underside - crossing.WaterLevel, structureTop - crossing.WaterLevel);
        // The same crossing is asked for its ship's way by its deck's height, raise, piers, ends and keep-out, many times each.
        var asked = (crossing.FromBank, crossing.Direction, crossing.Width, crossing.WaterLevel, deckWidth, shipWay, DeepWaterLanes);
        var kept = ChannelScratch.Mine(0).ChannelsOf(world);
        if (kept.TryGetValue(asked, out ShipWay? way)) return way;
        way = ReadChannel(crossing, world, deckWidth, shipWay);
        kept[asked] = way;
        return way;
    }

    /// <summary><see cref="NavigationChannel"/>'s reading of the terrain along <paramref name="crossing"/>, for a deck gap of
    /// <paramref name="deckWidth"/> and a way between the piers of <paramref name="shipWay"/>.</summary>
    private static ShipWay? ReadChannel(RoadCrossing crossing, WorldGenerator world, float deckWidth, float shipWay)
    {
        Vector2 At(float along) => crossing.FromBank + crossing.Direction * along;
        float Weight(float along)
        {
            return RoadWater.RiverAt(world, At(along));
        }
        int samples = Mathf.Max(1, Mathf.CeilToInt(crossing.Width / ChannelSampleSpacing));
        float step = crossing.Width / samples;
        // This thread's working rows (ChannelScratch): every slot up to samples is written before it is read.
        ChannelScratch scratch = ChannelScratch.Mine(samples + 1);
        float[] weights = scratch.Weights, depth = scratch.Depth;
        // The river's part (river and afloat) and the deep water (afloat), the longest run of each.
        int first = -1, last = -2, deepFirst = -1, deepLast = -2;
        for (int i = 0, run = -1, deepRun = -1; i <= samples; i++)
        {
            weights[i] = Weight(i * step);
            Vector2 p = At(i * step);
            float ground = RoadCrossingDetector.Ground(p.x, p.y, world);
            depth[i] = crossing.WaterLevel - ground;
            bool afloat = RoadCrossingDetector.Afloat(crossing.WaterLevel, ground);
            if (afloat)
            {
                if (deepRun < 0) deepRun = i;
                if (i - deepRun > deepLast - deepFirst) (deepFirst, deepLast) = (deepRun, i);
            }
            else deepRun = -1;
            if (!RoadWater.River(weights[i]) || !afloat)
            {
                run = -1;
                continue;
            }
            if (run < 0) run = i;
            if (i - run > last - first) (first, last) = (run, i);
        }
        bool river = (last - first) * step >= Ships.NarrowestWay;
        if (!river)
        {
            if (!DeepWaterLanes || (deepLast - deepFirst) * step < Ships.NarrowestWay)
                return null;
            (first, last) = (deepFirst, deepLast);
        }
        if ((last - first) * step < shipWay)
            return new ShipWay((first + last) * 0.5f * step, deckWidth, shipWay);

        // The centreline: the middle of a run of equal highest weights, or a single peak narrowed to its location; off a
        // river, the middle of the deep water.
        float centreline = (first + last) * 0.5f * step;
        if (river)
        {
            int peak = first;
            for (int i = first; i <= last; i++) if (weights[i] > weights[peak]) peak = i;
            int top = peak;
            while (top < last && weights[top + 1] >= weights[peak] - 1e-5f) top++;
            if (top > peak)
                centreline = (peak + top) * 0.5f * step;
            else
            {
                float lo = Mathf.Max(0f, (peak - 1) * step), hi = Mathf.Min(crossing.Width, (peak + 1) * step);
                for (int k = 0; k < 24; k++)
                {
                    float x = lo + (hi - lo) / 3f, y = hi - (hi - lo) / 3f;
                    if (Weight(x) < Weight(y)) lo = x; else hi = y;
                }
                centreline = (lo + hi) * 0.5f;
            }
        }

        // Slide a ship's way along the river's part, or the deep water, to its deepest water.
        float from = first * step + shipWay * 0.5f, to = last * step - shipWay * 0.5f;
        float best = from, bestMin = float.MinValue, bestMean = float.MinValue;
        void Try(float centre)
        {
            float min = float.MaxValue, sum = 0f;
            int count = 0;
            int i0 = Mathf.Max(first, Mathf.CeilToInt((centre - shipWay * 0.5f) / step - 1e-4f));
            int i1 = Mathf.Min(last, Mathf.FloorToInt((centre + shipWay * 0.5f) / step + 1e-4f));
            for (int i = i0; i <= i1; i++)
            {
                min = Mathf.Min(min, depth[i]);
                sum += depth[i];
                count++;
            }
            if (count == 0) return;
            float mean = sum / count;
            const float same = 1e-3f;
            bool better = min > bestMin + same
                || (min >= bestMin - same && (mean > bestMean + same
                    || (mean >= bestMean - same && FloatBits.Abs(centre - centreline) < FloatBits.Abs(best - centreline))));
            if (!better) return;
            best = centre;
            bestMin = min;
            bestMean = mean;
        }
        for (float c = from; c < to; c += step) Try(c);
        Try(to);
        if (centreline > from && centreline < to) Try(centreline);
        return new ShipWay(best, deckWidth, shipWay);
    }

    /// <summary>Lets go of this thread's kept ship's ways, its island built.</summary>
    internal static void ForgetThreadChannels() => ChannelScratch.Forget();

    /// <summary>Each thread's river weights and depths across a crossing for <see cref="NavigationChannel"/>, grown to the widest
    /// asked: a viaduct's ship way is asked for every valley crossing a road's search prices, and two fresh rows each time were
    /// garbage. NavigationChannel holds neither past its return and is not entered again from inside.</summary>
    private sealed class ChannelScratch : RoadNetworkGenerator.GenerationScratch
    {
        public float[] Weights = new float[64], Depth = new float[64];
        /// <summary>The most ship's ways kept at once; past it they are read afresh.</summary>
        private const int MostKept = 8192;
        private readonly Dictionary<(Vector2 from, Vector2 direction, float width, float water, float deck, float way, bool deep), ShipWay?> m_channels = new();
        /// <summary>Held weakly: a thread's kept ways outlast its island, and must not keep a world left behind.</summary>
        private System.WeakReference<WorldGenerator>? m_world;
        private int m_ground;
        /// <summary>The ship's ways read in <paramref name="world"/> on its planning ground as it stands (RoadStairRuns.GroundGeneration).</summary>
        internal Dictionary<(Vector2 from, Vector2 direction, float width, float water, float deck, float way, bool deep), ShipWay?> ChannelsOf(WorldGenerator world)
        {
            int ground = RoadStairRuns.GroundGeneration;
            bool same = m_world != null && m_world.TryGetTarget(out WorldGenerator? kept) && ReferenceEquals(kept, world);
            if (!same || m_ground != ground || m_channels.Count >= MostKept)
            {
                m_channels.Clear();
                if (!same) m_world = new System.WeakReference<WorldGenerator>(world);
                m_ground = ground;
            }
            return m_channels;
        }
        internal override void Clear() { m_channels.Clear(); m_world = null; }
        [System.ThreadStatic] private static ChannelScratch? t_mine;
        internal static void Forget() => t_mine?.Clear();
        internal static ChannelScratch Mine(int length)
        {
            ChannelScratch mine = t_mine is { Released: false } kept ? kept : t_mine = new ChannelScratch();
            if (mine.Weights.Length < length)
            {
                int n = System.Math.Max(length, 2 * mine.Weights.Length);
                mine.Weights = new float[n];
                mine.Depth = new float[n];
            }
            return mine;
        }
    }

    // ---------------------------------------------------------- snap points

    // Measured off the prefabs in game (valheimCLI cli_piece_geometry):
    //   wood_floor  snaps at its four corners      (+-1, 0, +-1)
    //   wood_beam   snaps at its two ends          (+-1, 0, 0)
    //   wood_pole2  snaps top and bottom           (0, +-1, 0)
    //   wood_stair  snaps HIGH (+-1, 1, -1), LOW (+-1, 0, +1)
    private static readonly Vector3[] FloorSnaps = { new(1, 0, -1), new(-1, 0, -1), new(1, 0, 1), new(-1, 0, 1) };
    private static readonly Vector3[] BeamSnaps = { new(-1, 0, 0), new(1, 0, 0) };
    private static readonly Vector3[] PoleSnaps = { new(0, 1, 0), new(0, -1, 0) };
    private static readonly Vector3[] StairSnaps = { new(-1, 1, -1), new(1, 1, -1), new(-1, 0, 1), new(1, 0, 1) };
    // The railed kits' (read off the vanilla prefabs' snappoint children, ValheimRIP):
    //   wood_pole     snaps top and bottom           (0, +-0.5, 0)
    //   wood_beam_26  snaps LOW (-1, 0, 0), HIGH (1, 1, 0)
    //   wood_beam_67  snaps LOW (-1, 0, 0), HIGH (1, 4, 0)
    private static readonly Vector3[] ShortPoleSnaps = { new(0, 0.5f, 0), new(0, -0.5f, 0) };
    private static readonly Vector3[] StairRailSnaps = { new(-1, 0, 0), new(1, 1, 0) };
    private static readonly Vector3[] BraceSnaps = { new(-1, 0, 0), new(1, 4, 0) };
    // The stone kit's (read off the vanilla prefabs' snappoint children, ValheimRIP):
    //   stone_floor_2x2  snaps at its eight corners          (+-1, +-0.5, +-1)
    //   stone_wall_2x1   snaps at its eight corners          (+-1, +-0.5, +-0.5)
    //   stone_arch       snaps at its tall end, top and bottom (1, +-0.5, +-0.5), on its crown (-1, 0.5, +-0.5)
    //   stone_stair      snaps HIGH (+-1, 1, -1), LOW (+-1, 0, 1), under its top edge (+-1, 0, -1)
    //   stone_pillar     snaps at its eight corners          (+-0.5, +-1, +-0.5)
    private static readonly Vector3[] StoneFloorSnaps = Corners(1f, 0.5f, 1f);
    private static readonly Vector3[] StoneBlockSnaps = Corners(1f, 0.5f, 0.5f);
    private static readonly Vector3[] StoneArchSnaps =
        { new(1, 0.5f, 0.5f), new(1, 0.5f, -0.5f), new(1, -0.5f, 0.5f), new(1, -0.5f, -0.5f), new(-1, 0.5f, 0.5f), new(-1, 0.5f, -0.5f) };
    private static readonly Vector3[] StoneStairSnaps = { new(-1, 1, -1), new(1, 1, -1), new(-1, 0, 1), new(1, 0, 1), new(-1, 0, -1), new(1, 0, -1) };
    private static readonly Vector3[] StonePillarSnaps = Corners(0.5f, 1f, 0.5f);

    /// <summary>A box's eight corners, half its size along each axis from its centre.</summary>
    private static Vector3[] Corners(float x, float y, float z)
    {
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
            corners[i] = new Vector3((i & 1) == 0 ? -x : x, (i & 2) == 0 ? -y : y, (i & 4) == 0 ? -z : z);
        return corners;
    }

    /// <summary>
    /// A piece's snap points in the world, from the prefab's measured local
    /// snaps and the rotation the game applies when spawning it
    /// (Quaternion.Euler(pitch, yaw, roll), which Unity composes as
    /// yaw about y, then pitch about x, then roll about z, applied to the
    /// local vector in the order roll, pitch, yaw). This is what "two pieces
    /// meet" means for a player: a snap of one lands on a snap of the other.
    /// </summary>
    public static Vector3[] SnapPoints(StructurePiece piece)
    {
        Vector3[] local = piece.Prefab switch
        {
            DeckPrefab => FloorSnaps,
            BeamPrefab => BeamSnaps,
            StairPrefab or DvergrWoodBridge.StairPrefab => StairSnaps,
            PostPrefab => PoleSnaps,
            RailPostPrefab => ShortPoleSnaps,
            StairRailPrefab => StairRailSnaps,
            BracePrefab => BraceSnaps,
            StoneFloorPrefab => StoneFloorSnaps,
            StonePierBlock => StoneBlockSnaps,
            StoneArchPrefab => StoneArchSnaps,
            StoneStairPrefab => StoneStairSnaps,
            StonePillarPrefab => StonePillarSnaps,
            _ => System.Array.Empty<Vector3>(),
        };
        Vector3[] world = new Vector3[local.Length];
        for (int i = 0; i < local.Length; i++)
            world[i] = piece.Position + Rotate(local[i], piece.PitchDegrees, piece.YawDegrees, piece.RollDegrees);
        return world;
    }

    /// <summary>Unity's Euler convention, spelled out so the tests can rely on
    /// it without a Quaternion: roll about z, then pitch about x, then yaw
    /// about y.</summary>
    public static Vector3 Rotate(Vector3 v, float pitchDeg, float yawDeg, float rollDeg)
    {
        const float k = Mathf.PI / 180f;
        float cr = Mathf.Cos(rollDeg * k), sr = Mathf.Sin(rollDeg * k);
        v = new Vector3(cr * v.x - sr * v.y, sr * v.x + cr * v.y, v.z);
        float cp = Mathf.Cos(pitchDeg * k), sp = Mathf.Sin(pitchDeg * k);
        v = new Vector3(v.x, cp * v.y - sp * v.z, sp * v.y + cp * v.z);
        float cy = Mathf.Cos(yawDeg * k), sy = Mathf.Sin(yawDeg * k);
        return new Vector3(cy * v.x + sy * v.z, v.y, -sy * v.x + cy * v.z);
    }

    // ---------------------------------------------------------------- ruin

    /// <summary>
    /// Every random decision in a bridge, keyed by WHAT it decides rather than
    /// by draw order: (world seed, crossing, bay, side, role). Adding a piece
    /// on one side therefore cannot reshuffle the damage on the other, a
    /// respawn reproduces the same ruin, and the two lanes of one bay are
    /// ruined independently because they are different keys.
    /// </summary>
    public readonly struct Ruin
    {
        private readonly int m_seed;
        public Ruin(int worldSeed, RoadCrossing crossing) => m_seed = worldSeed ^ StableSeed(crossing);

        public const int RoleStation = 1, RoleDeck = 2, RoleStub = 4, RoleDebris = 5,
            RolePostHealth = 6, RoleBeamHealth = 7, RoleDeckHealth = 8, RoleStairHealth = 9, RoleColumnHealth = 10;
        public const int Left = -1, Centre = 0, Right = 1;

        /// <summary>A stable float in [0, 1).
        ///
        /// The four keys are folded into one 32-bit word with distinct odd
        /// multipliers and the word is finalised TWICE with murmur3's fmix32.
        /// Mixed once per key with an XOR, two rolls that
        /// differ only in the role -- "does this station stand" and "does its
        /// ruin leave a stub" -- come out correlated strongly enough that every
        /// dead station in 100 seeds rolls a stub and none topples. The roles
        /// have to be independent for the ruin to look like ruin.
        /// </summary>
        public float Roll(int bay, int side, int role, int extra = 0)
        {
            unchecked
            {
                uint h = (uint)m_seed * 0x9E3779B1u;
                h += (uint)bay * 0x85EBCA6Bu;
                h = Fmix(h);
                h += (uint)(side + 7) * 0xC2B2AE35u;
                h = Fmix(h);
                h += (uint)role * 0x27D4EB2Fu;
                h = Fmix(h);
                h += (uint)extra * 0x165667B1u;
                h = Fmix(Fmix(h));
                return (h >> 8) * (1f / 16777216f);
            }
        }

        public float Health(int bay, int side, int role, int extra = 0) =>
            RuinHealthMin + Roll(bay, side, role, extra) * (RuinHealthMax - RuinHealthMin);

        /// <summary>Its own role, apart from every kit's (wood 1-10, Dvergr wood 11-14, railed 15-19 and 32-34, viaduct 21-28 and its raise 36,
        /// stone 29-31).</summary>
        private const int RoleLocationHealth = 35;

        /// <summary>
        /// Every piece damaged as vanilla damages a location's pieces (<see cref="LocationDamageMin"/> to
        /// <see cref="LocationDamageMax"/> of its health), fixed per crossing and world seed: the roll is keyed by the piece's
        /// place and prefab, not drawn from Unity's random state, so the server and every reload agree. Every kit's ruin
        /// damages its pieces here (<see cref="BridgeRuin"/>).
        /// </summary>
        public void ApplyLocationDamage(List<StructurePiece> pieces)
        {
            foreach (StructurePiece p in pieces)
            {
                int key = unchecked(Mathf.RoundToInt(p.Position.x * 2f) * 73856093 ^ Mathf.RoundToInt(p.Position.z * 2f) * 19349663);
                int side = Mathf.RoundToInt(p.Position.y * 2f);
                int extra = StableHash(p.Prefab) ^ Mathf.RoundToInt(p.YawDegrees);
                p.HealthFraction = LocationHealth(Roll(key, side, RoleLocationHealth, extra));
            }
        }

        /// <summary>A hash of a prefab name that is the same in every process (string.GetHashCode is not on .NET Core).</summary>
        private static int StableHash(string? s)
        {
            unchecked
            {
                int h = 17;
                if (s != null) foreach (char ch in s) h = h * 31 + ch;
                return h;
            }
        }

        /// <summary>murmur3's 32-bit finaliser.</summary>
        private static uint Fmix(uint h)
        {
            unchecked
            {
                h ^= h >> 16; h *= 0x85EBCA6Bu;
                h ^= h >> 13; h *= 0xC2B2AE35u;
                h ^= h >> 16;
                return h;
            }
        }
    }

    // --------------------------------------------------------------- solve

    // ---------------------------------------------------------------- emit

    /// <summary>A ford span's deck height: clear of the higher bank by
    /// FordSpanDeckRise (its ground before roads, RoadNetworkGenerator.GroundBeforeRoads) and of the water by FordSpanDeckClearance, and no lower
    /// than any deck (<see cref="MinDeck"/>).</summary>
    public static float SpanDeckHeight(RoadCrossing crossing, WorldGenerator world)
    {
        float bankFromH = RoadNetworkGenerator.GroundBeforeRoads(crossing.FromBank.x, crossing.FromBank.y, world);
        float bankToH = RoadNetworkGenerator.GroundBeforeRoads(crossing.ToBank.x, crossing.ToBank.y, world);
        return Mathf.Max(Mathf.Max(bankFromH, bankToH) + RoadConstants.FordSpanDeckRise,
            Mathf.Max(crossing.WaterLevel + RoadConstants.FordSpanDeckClearance, MinDeck(crossing.WaterLevel)));
    }

    /// <summary>A wooden kit's walking surface: a ford span's footbridge (<see cref="SpanDeckHeight"/>), else the bridge's
    /// (<see cref="DeckHeight"/>).</summary>
    public static float WoodDeckHeight(RoadCrossing crossing, WorldGenerator world) =>
        crossing.Kind == CrossingKind.Ford ? SpanDeckHeight(crossing, world) : DeckHeight(crossing, world);

    /// <summary>A bridge's pieces wholly in its finished ground (<paramref name="ground"/> at the whole-metre vertices, what
    /// burial reads) left out where the rest of the bridge stands without them, the bridge read by the support rule as its
    /// check reads it (<see cref="ViaductSupport.Of(WorldGenerator, IReadOnlyList{StructurePiece})"/>):
    /// BuriedPieces.Omit, the one owner, as the viaduct (DvergrViaduct.LeaveOutBuried) and the staircases leave theirs out.
    /// Only <paramref name="candidate"/>'s pieces: those the kit laid where they may be buried (its end stairs, the stone
    /// kit's pieces laid in its frame).</summary>
    internal static void LeaveOutBuried(List<StructurePiece> pieces, System.Func<Vector2, float> ground,
        WorldGenerator world, System.Func<StructurePiece, bool> candidate, RoadRules rules) =>
        BuriedPieces.Omit(pieces, (x, z) => ground(new Vector2(x, z)), laid => ViaductSupport.Of(world, laid, rules), candidate);

    /// <summary>
    /// The pieces of a kit's bridge that would stand on its own end steps (a stone railing's last top-course block, a railed span's end
    /// braces), judged standing on the end flights that lay an end's steps (one owner
    /// for an end's steps): the support rule (<see cref="ViaductSupport.Of(WorldGenerator, IReadOnlyList{StructurePiece})"/>, the
    /// one owner) reads the bridge with the crossing's end flights as met (StructureEnds.End.Flight, its pieces as laid,
    /// StairRun.FromPlan) and a piece of the bridge it finds falling is left out, again until none is (a piece left out takes
    /// support from those it held): kept where it holds, never laid to fall (reject, never protect). Where a piece falls only
    /// against one the rule does not read (a wooden stair) it is no verdict, as the rule's reading of a kit says
    /// (BridgeStructures.Read), and kept. Before an end is met (no flight) nothing stands under them.
    /// </summary>
    internal static void HeldOnTheEndFlights(List<StructurePiece> pieces, RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (pieces.Count == 0) return;
        var flights = new List<StructurePiece>();
        foreach (StructureEnds.End? e in new[] { crossing.FromEnd, crossing.ToEnd })
            if (e is StructureEnds.End { Flight: DeckFlight f })
                flights.AddRange(StairRun.FromPlan(f.Foot, e.Value.Edge, RoadStairRuns.WidthOf(f.Plan), f.Plan, f.Kit).Pieces);
        // Only what stood on the end steps: the pieces within a bay (DeckSpan) of an end's edge, past it included. Any other piece the
        // rule breaks is the kit's verdict (BridgeStructures.CheckSupport refuses the kit), never left out here.
        var (near, far) = BridgeStructures.Ends(crossing, world, rules);
        bool AtAnEnd(StructurePiece p)
        {
            var at = new Vector2(p.Position.x, p.Position.z);
            return Vector2.Dot(at - near.Edge, near.Up) < DeckSpan || Vector2.Dot(at - far.Edge, far.Up) < DeckSpan;
        }
        var own = new HashSet<StructurePiece>(pieces.FindAll(p => AtAnEnd(p)));
        for (int round = 0; round <= pieces.Count; round++)
        {
            var all = new List<StructurePiece>(pieces);
            all.AddRange(flights);
            var drop = new HashSet<StructurePiece>();
            foreach (ViaductSupport.Held h in ViaductSupport.Of(world, all, rules))
                if (h.Falls && !h.ThroughUnread && own.Contains(h.Piece)) drop.Add(h.Piece);
            if (drop.Count == 0) return;
            pieces.RemoveAll(drop.Contains);
        }
    }

    /// <summary>The ground a structure's ends are decided on (the road's levelling is made from them): the levelled ground before roads (RoadNetworkGenerator.GroundBeforeRoads), as StructureEnds meets them.</summary>
    internal static System.Func<Vector2, float> Generator(WorldGenerator world) => RoadNetworkGenerator.GroundBeforeRoads(world);

    /// <summary>
    /// The two ends of a bridge or a ford's spanned footbridge in every kit but the viaduct, as the bank takes them
    /// (StructureEnds.Natural), near end first: the stairs whose foot sits nearest the ground the road arrives on, by the one end
    /// owner (StructureEnds.Decide, as a viaduct's, DvergrViaduct.NaturalEnds). The road meets them as the one owner decides (StructureEnds.MeetEnds), which may lay
    /// fewer. Unset for a span too short for a deck.
    /// </summary>
    internal static (StructureEnds.End near, StructureEnds.End far) NaturalEnds(RoadCrossing crossing, WorldGenerator world)
    {
        bool span = crossing != null && crossing.Kind == CrossingKind.Ford && crossing.Style == FordStyle.Span;
        if (crossing == null || world == null || !BridgeStructures.HasDeck(crossing) || crossing.Width < DeckSpan) return default;
        Vector2 dir = crossing.Direction;
        float deckH = span ? SpanDeckHeight(crossing, world) : DeckHeight(crossing, world);
        Vector2 deckEnd = crossing.FromBank + dir * BuiltLength(crossing.Width);
        System.Func<Vector2, float> ground = Generator(world);
        return (StructureEnds.Decide(crossing.FromBank, dir, deckH, ground), StructureEnds.Decide(deckEnd, -dir, deckH, ground));
    }

    /// <summary>
    /// Whether each of a crossing's two stair runs reaches the dirt, near end
    /// first. The answer is geometry, not ruin -- a missing step is a repair,
    /// a run that never lands is a crossing this layout cannot walk off --
    /// so the diagnostic reports it apart from the missing pieces. An end the
    /// road met (<see cref="RoadCrossing.FromEnd"/>) lands on the road; one not met is walked off onto the ground before roads by the
    /// one walk-onto reader of a structure end (StructureEnds.WalksOntoItsRoad).
    /// </summary>
    public static (bool near, bool far) StairRunsLand(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null || world == null || crossing.Width < DeckSpan)
            return (true, true);
        bool span = crossing.Kind == CrossingKind.Ford && crossing.Style == FordStyle.Span;
        if (crossing.Kind == CrossingKind.Ford && !span)
            return (true, true);   // a wading or raised ford is road, not pieces

        var (near, far) = StructureEnds.Of(crossing, world, rules);
        System.Func<Vector2, float> ground = Generator(world);
        bool Lands(StructureEnds.End end, bool met) =>
            met || StructureEnds.WalksOntoItsRoad(end, (x, z) => ground(new Vector2(x, z)), out _);
        return (Lands(near, crossing.FromEnd != null), Lands(far, crossing.ToEnd != null));
    }

    /// <summary>A column of <paramref name="segment"/>-long posts (origin at their centre) from topHeight down until one
    /// is buried in the ground (grounded by construction).
    /// <para><paramref name="toFoot"/>: stop instead at the first post whose foot is in the ground (within the game's support
    /// growth of it, where the game grounds it: <see cref="SupportGraph.Against"/>), and lay none where the top already is; the
    /// railed kits' columns (<see cref="RailedKit"/>) stand on the ground as the hand-built reference's do.</para>
    /// <para>Over ground not known (NaN, <see cref="StructureGround"/>) none: no post reaches it, and the solve that read it
    /// lays nothing (<see cref="BridgeStructures.Solve"/>).</para></summary>
    internal static void EmitColumn(List<StructurePiece> pieces, Vector2 pos, float ground, float topHeight, float yaw, float health,
        string postPrefab = PostPrefab, float segment = PostSegment, bool toFoot = false)
    {
        if (float.IsNaN(ground)) return;
        if (toFoot ? SupportGraph.Against(ground, ground, topHeight, topHeight) != SupportGraph.Terrain.Over : topHeight <= ground - segment)
            return;
        for (float top = topHeight; ; top -= segment)
        {
            float center = top - segment * 0.5f;
            pieces.Add(new StructurePiece
            {
                Kind = StructurePieceKind.Post,
                Prefab = postPrefab,
                Position = new Vector3(pos.x, center, pos.y),
                YawDegrees = yaw,
                HealthFraction = health,
            });
            if (toFoot ? SupportGraph.Against(ground, ground, top - segment, top - segment) != SupportGraph.Terrain.Over : center <= ground)
                break;
        }
    }

    /// <summary>A toppled pole settled into the bed, displaced to the side of
    /// the crossing line (never along it toward the fairway), on <paramref name="groundAt"/>, the ground the kit is laid
    /// on.</summary>
    private static void EmitDebris(List<StructurePiece> pieces, Vector2 station, Vector2 dir, System.Func<Vector2, float> groundAt, Ruin r, int bay)
    {
        Vector2 side = new(-dir.y, dir.x);
        float offset = 1f + r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 1) * 2f;
        if (r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 2) < 0.5f) offset = -offset;

        Vector2 pos = station + side * offset;
        float ground = groundAt(pos);
        pieces.Add(new StructurePiece
        {
            Kind = StructurePieceKind.Debris,
            Prefab = DebrisPrefab,
            Position = new Vector3(pos.x, ground + 0.2f, pos.y),
            YawDegrees = r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 3) * 360f,
            PitchDegrees = 50f + r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 4) * 70f, // toppled, not standing
            RollDegrees = r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 5) * 30f,
            HealthFraction = 0.2f + r.Roll(bay, Ruin.Centre, Ruin.RoleDebris, 6) * 0.2f,
        });
    }

    /// <summary>Unity yaw (degrees about +y) that turns local +z onto a world XZ direction.</summary>
    public static float YawDegrees(Vector2 dir) => Mathf.Atan2(dir.x, dir.y) * 180f / Mathf.PI;

    // ------------------------------------------------- placeable headings

    /// <summary>
    /// Vanilla's build rotation step (Player.m_placeRotationDegrees): the
    /// hammer turns a ghost only in these steps, and its copy-the-rotation-of-
    /// this-piece path rounds an existing piece's yaw to them too. Sixteen
    /// headings, and nothing between. A piece on any other heading is one no
    /// player can reproduce, which is why a crossing that carries pieces is
    /// laid out on one of these lines rather than on the road's own bearing.
    /// </summary>
    public const float PlaceableHeadingStep = 22.5f;
    public const int PlaceableHeadings = 16;

    /// <summary>The unit direction of a heading, inverse of YawDegrees.</summary>
    public static Vector2 HeadingDirection(float yawDegrees)
    {
        float rad = yawDegrees * Mathf.PI / 180f;
        return new Vector2(Mathf.Sin(rad), Mathf.Cos(rad));
    }

    /// <summary>A structure's line between <paramref name="a"/> and <paramref name="b"/> on the hammer's nearest heading
    /// (<see cref="StairLayout.SnapHeading"/>), turned about its middle at its own length: each end moves at most
    /// length/2 x sin(half a step) across the line. A line already on a heading is kept. The search's one turn for a jump on a
    /// knight's heading (4.1 degrees off the hammer's nearest; the grid's eight are on it): a bridge's and a viaduct's.</summary>
    public static (Vector2 from, Vector2 to) TurnedOntoPlaceableHeading(Vector2 a, Vector2 b)
    {
        float length = Vector2.Distance(a, b);
        if (length < 1e-3f) return (a, b);
        float yaw = YawDegrees((b - a) * (1f / length));
        if (HeadingIsPlaceable(yaw)) return (a, b);
        Vector2 middle = (a + b) * 0.5f, along = HeadingDirection(StairLayout.SnapHeading(yaw)) * (length * 0.5f);
        return (middle - along, middle + along);
    }

    /// <summary>Whether a heading is one the hammer can produce: within <paramref name="toleranceDegrees"/> of its snap
    /// (<see cref="StairLayout.SnapHeading"/>, which wraps into 0..360), the turn between them taken the short way round.</summary>
    public static bool HeadingIsPlaceable(float yawDegrees, float toleranceDegrees = 0.05f) =>
        FloatBits.Abs(StairLayout.Wrap(yawDegrees - StairLayout.SnapHeading(yawDegrees) + 180f) - 180f) <= toleranceDegrees;

    /// <summary>The admissible headings for a bearing, NEAREST FIRST: the one
    /// it rounds to, then its two neighbours, and so on outward. A site whose
    /// nearest line does not reach land on both banks may still be crossable
    /// on the next one, which is the whole point of offering more than one --
    /// but the further the line turns, the further the bridgeheads walk along
    /// the shore from where routing put them, so the search is bounded by the
    /// caller and the nearest workable line always wins.</summary>
    public static IEnumerable<float> NearestPlaceableHeadings(float yawDegrees, int count = 3)
    {
        float nearest = StairLayout.SnapHeading(yawDegrees);
        yield return nearest;
        for (int k = 1; k <= count / 2 && k * 2 + 1 <= PlaceableHeadings; k++)
        {
            yield return nearest - k * PlaceableHeadingStep;
            yield return nearest + k * PlaceableHeadingStep;
        }
    }

    /// <summary>Per-site seed from the crossing's centre, so a world regenerates with the same ruins.</summary>
    public static int StableSeed(RoadCrossing crossing)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + Mathf.RoundToInt(crossing.Center.x * 10f);
            h = h * 31 + Mathf.RoundToInt(crossing.Center.y * 10f);
            return h;
        }
    }
}
