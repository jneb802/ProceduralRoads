using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A flat piece a turn's wedge may be filled with: <see cref="Across"/>
/// metres across its heading, <see cref="Depth"/> along it.</summary>
public readonly struct FillerKind
{
    public readonly string Prefab;
    public readonly float Across;
    public readonly float Depth;

    public FillerKind(string prefab, float across, float depth)
    {
        Prefab = prefab; Across = across; Depth = depth;
    }
}

/// <summary>
/// The pieces one staircase is built of. Every kit's stair is the same 2 x 2 m
/// with a 1 m rise, so the layout is the same whatever it is built of; the
/// floors, fillers and supports differ in thickness and height. Sizes from
/// cli_piece_geometry, Valheim 1.0.16.
///
/// Materials by biome: black marble in the Mistlands, stone everywhere else.
/// </summary>
public sealed class StairKit
{
    public readonly string Name;
    /// <summary>2 x 2 m, 1 m rise; origin at the foot, centred; climbs toward local -z.</summary>
    public readonly string Stair;
    /// <summary>2 x 2 m floor; its walking surface stands <see cref="FloorTop"/> above its origin.</summary>
    public readonly string Floor;
    public readonly float FloorTop;
    public readonly float FloorThickness;
    /// <summary>Flat pieces for a turn's wedge, as thick as the floor and level with it.</summary>
    public readonly FillerKind[] Fillers;

    /// <summary>A flat piece's footprint by its prefab: one of <see cref="Fillers"/>, else a 2 x 2 floor.</summary>
    internal FillerKind FlatOf(string prefab)
    {
        foreach (FillerKind flat in Fillers) if (flat.Prefab == prefab) return flat;
        return new FillerKind(prefab, StairLayout.PieceRun, StairLayout.PieceRun);
    }

    /// <summary>The kit's flat piece a lane wide and half a floor deep (stone's stone_wall_2x1, black marble's
    /// blackmarble_2x1x1), one of its <see cref="Fillers"/>, as thick as its floor and level with it; null where the kit has
    /// none (the wooden kits: a 2x2 deck or plank only). Laid as a floor where a join's tops stand aside by less than a lane
    /// (StairLayout.JoinTops' small-piece join), its footprint read by <see cref="FlatOf"/> as every flat piece's is.</summary>
    internal FillerKind? HalfFloor
    {
        get
        {
            foreach (FillerKind flat in Fillers)
                if (FloatBits.Abs(flat.Across - StairLayout.PieceRun) < 0.01f && FloatBits.Abs(flat.Depth - StairLayout.PieceRun / 2f) < 0.01f) return flat;
            return null;
        }
    }

    /// <summary>The kit's number in the built staircases' record (<see cref="BuiltStairs"/>): fixed, never reused; 0 names no
    /// kit. Numbers 3 ("wood") and 6 ("blackmarbleparapet") are reserved and never reused.</summary>
    public readonly int Number;

    /// <summary>Built-in and custom staircase kit kinds (values match each kit's fixed <see cref="Number"/> in <see cref="BuiltStairs"/>).</summary>
    public enum Kind
    {
        Stone = 1,
        BlackMarble = 2,
        DvergrWood = 4,
        Wood = 5,
        Custom = 7,
    }

    /// <summary>The kit's <see cref="Kind"/> (<see cref="Kind.Custom"/> for custom parametric kits registered via <see cref="StairKitApi"/>).</summary>
    public readonly Kind KitKind;

    /// <summary>The blocks a wall under its pieces is laid of (<see cref="StairSupport"/>'s walls): a 2 x 1 stretcher and a
    /// 1 x 1 header, a course thick: stone's and black marble's own blocks (black marble walls only a wide staircase's inside lanes,
    /// StairLanes, unless <see cref="Walled"/>).</summary>
    internal readonly string? WallStretcher, WallHeader;

    /// <summary>The arch piece used to span an open arch gap over a lower walk or road (<see cref="StairSupport"/>), and its measured height (<see cref="BuriedPieces.DataOf"/>); null / 0 for kits that cannot arch-bridge.</summary>
    internal readonly string? ArchSpanPrefab;
    internal readonly float ArchSpanHeight;

    /// <summary>Held by black marble's stepped cornice columns (<see cref="StairSupport"/>), not stone's walls and arches; with
    /// <see cref="Walled"/> too, walled up to <see cref="StairSupport.WallHeight"/> and held by its cornices higher.</summary>
    internal readonly bool Cornices;

    /// <summary>Walled up to <see cref="StairSupport.WallHeight"/> (stone; the gallery's black marble): black marble is not.</summary>
    internal readonly bool Walled;

    /// <summary>Hangs vines on its supports (<see cref="StairSupport"/>, through <see cref="ProceduralRoads.Vines"/>): black marble, on its
    /// cornice columns and its walls. Stone hangs none yet (its walls and arches could, through the same owner).</summary>
    internal readonly bool Vines;

    /// <summary>The wooden kits (<see cref="Wooden"/>): held by columns of this post (<see cref="StairSupport"/>'s posts, laid as a
    /// bridge's end steps are carried, BridgeLayout.EmitColumn), <see cref="PostSegment"/> a post, under every
    /// <see cref="PostEvery"/>th stair and every floor over the ground, up to the wood support ceiling
    /// (BridgeLayout.RailedMaxColumn); null for the stone kits, held by walls, arches and cornices.</summary>
    internal readonly string? Post;
    internal readonly float PostSegment;
    internal readonly int PostEvery;

    /// <summary>The railing style a kit lays along a staircase's open edges (<see cref="StairRailing.Lay"/>).</summary>
    public enum RailingKind { None, Wood, Parapet }

    /// <summary>The railing style this kit lays (<see cref="StairRailing.Lay"/>): wooden posts and rails for stone and wooden
    /// bridge flights; the stepped black marble parapet for black marble staircases and viaduct deck flights; none for the
    /// Dvergr wood kit.</summary>
    public readonly RailingKind Railing;

    /// <summary>Railed (<see cref="StairRailing"/>): every kit with a railing style other than <see cref="RailingKind.None"/>.</summary>
    internal bool Railed => Railing != RailingKind.None;

    /// <summary>The parapet pieces this kit lays when <see cref="Railing"/> is <see cref="RailingKind.Parapet"/>: sloping side
    /// piece, cap cube, 2 m course block, and 1 m half-course block; null for non-parapet kits.</summary>
    internal readonly string? ParapetSlope, ParapetCap, ParapetCourse, ParapetHalfCourse;

    /// <summary>Its floors laid as the Dvergr wood bridge's deck is (<see cref="DvergrWoodBridge.Plank"/>s across the way,
    /// <see cref="DvergrWoodBridge.PlankPitch"/> apart, centred on the row, alternating end for end): its <see cref="Floor"/> is the
    /// plank, a floor piece of its layout a row's lane, and the planks laid across the row's middle (<see cref="Dress"/>).</summary>
    internal readonly bool Planks;

    private StairKit(int number, string name, string stair, string floor, float floorTop, float floorThickness, FillerKind[] fillers,
        string? wallStretcher = null, string? wallHeader = null, bool cornices = false, bool walled = false, bool vines = false,
        string? post = null, float postSegment = 0f, int postEvery = 1, RailingKind railing = RailingKind.Wood, bool planks = false,
        string? parapetSlope = null, string? parapetCap = null, string? parapetCourse = null, string? parapetHalfCourse = null,
        string? archSpanPrefab = null)
    {
        Number = number; Name = name; Stair = stair; Floor = floor; FloorTop = floorTop; FloorThickness = floorThickness;
        KitKind = number switch
        {
            2 => Kind.BlackMarble,
            4 => Kind.DvergrWood,
            5 => Kind.Wood,
            7 => Kind.Custom,
            _ => Kind.Stone,
        };
        Fillers = fillers; WallStretcher = wallStretcher; WallHeader = wallHeader; Cornices = cornices; Walled = walled; Vines = vines;
        Post = post; PostSegment = postSegment; PostEvery = postEvery; Railing = railing; Planks = planks;
        ParapetSlope = parapetSlope; ParapetCap = parapetCap; ParapetCourse = parapetCourse; ParapetHalfCourse = parapetHalfCourse;
        ArchSpanPrefab = archSpanPrefab;
        ArchSpanHeight = archSpanPrefab != null ? MeasuredHeight(archSpanPrefab) : 0f;
    }

    /// <summary>The version of the kits' laying over a staircase's layout (<see cref="Dress"/>), stamped on every staircase
    /// it lays (<see cref="BuiltSite.Layout"/>): raised with any change to the pieces a kit lays.</summary>
    public const int DressingVersion = 26;

    /// <summary>
    /// The pieces this kit lays over a staircase's layout, when its first zone is built (<see cref="StairStructures.Build"/>):
    /// the network saved the layout (its steps, floors and the fillers of its turns and joins, settled on the finished
    /// ground), and the kit lays them and what holds them up here, with this build's kits, and saved then
    /// (<see cref="StairSupport.Lay"/> on the <paramref name="natural"/> ground, as places leave it before the network's earthwork,
    /// and the <paramref name="finished"/> ground), and its railing
    /// (<see cref="StairRailing"/>). Supports an
    /// older layout saved with it are left out for the kit's own.
    /// <para>The builder's response to the game's support rule (docs/OWNERS.md, support estimates and responses): where the
    /// rule (<see cref="SupportGraph.Settle"/>, read by <see cref="StairSupport.Lay"/>) breaks a walking piece held as its
    /// layout's ground chose, its walking pieces wholly in the <paramref name="finished"/> ground left out first where the rest
    /// stands without them (<see cref="BuriedPieces.Omit"/>, as the network's settling does), (<see cref="StairSupport.Shortfall.Falling"/>: a road's cut under it, a location's ground other than
    /// expected), every piece is held again as <see cref="StairSupport.Choose"/> chooses on the <paramref name="finished"/>
    /// ground it stands on (another style: a wall down to it, an arch into it); where the rule still breaks one, the
    /// staircase is refused: nothing is laid (an empty list, which nothing saves), and <paramref name="shortfall"/> says
    /// where. Its railing (wood) and its vines are not read by the rule; weathering takes only rails.</para>
    /// Raise <see cref="DressingVersion"/> with any change to what is laid.
    /// </summary>
    public List<StructurePiece> Dress(StairRun run, Func<float, float, float> natural, Func<int, int, float> finished, bool? weathered = null,
        StairSupport.Shortfall? shortfall = null, IReadOnlyList<StructurePiece>? beside = null,
        Func<float, float, Heightmap.Biome>? biomeAt = null) =>
        Dress(run, natural, finished, weathered, shortfall, beside, biomeAt, null);

    internal List<StructurePiece> Dress(StairRun run, Func<float, float, float> natural, Func<int, int, float> finished, bool? weathered,
        StairSupport.Shortfall? shortfall, IReadOnlyList<StructurePiece>? beside,
        Func<float, float, Heightmap.Biome>? biomeAt, StairSupport.ExternalWalkHit? externalWalkHit)
    {
        if (StairKitApi.HasAny && StairKitApi.TryDressRun(this, run, natural, finished, weathered, beside, biomeAt, out List<StructurePiece> customPieces))
            return customPieces;
        List<StructurePiece> walking = run.Pieces.FindAll(p => p.Kind != StructurePieceKind.StairSupport).ConvertAll(Copy);
        // The blocks its sideways steps are filled with are walking pieces of its own (StairRailing.StepBlocks), laid with the
        // rest: buried, held and refused as any filler.
        List<StructurePiece> steps = StairRailing.StepBlocks(this, walking, run.Ends, finished, beside, run.Width);
        walking.AddRange(steps);
        // A walking piece wholly in the ground it is built on left out where the rest stands without it, as the network's
        // settling leaves it out (BuriedPieces.Drop): one the rule breaks there is never laid.
        List<StructurePiece> buried = BuriedPieces.Omit(walking, finished, laid => StairSupport.Holding(laid, finished));
        var pieces = new List<StructurePiece>(walking);
        var vines = new List<StructurePiece>();
        var held = new StairSupport.Shortfall();
        List<StructurePiece> supports = StairSupport.Lay(this, walking, natural, finished, held, vines, biomeAt, run.Width, externalWalkHit);
        if (held.Falling.Count > 0)
        {
            vines.Clear();
            held = new StairSupport.Shortfall();
            supports = StairSupport.Lay(this, walking, (x, z) => BuriedPieces.MeshHeight(x, z, finished), finished, held, vines, biomeAt, run.Width, externalWalkHit);
        }
        shortfall?.Add(held);
        if (held.Falling.Count > 0) return new List<StructurePiece>();
        pieces.AddRange(supports);
        // Railed along the edges it is walked to as laid: a lane left out buried is ground walked on across from the lane
        // kept beside it, never an edge down the staircase's middle (StairRailing.Lay's buried).
        List<StructurePiece> railing = StairRailing.Lay(this, walking, run.Ends, finished, supports, beside, steps, run.Width,
            buried.FindAll(p => !steps.Contains(p)));
        if (Railing == RailingKind.Parapet)
            StairSupport.HoldParapet(pieces, railing, finished, beside);
        pieces.AddRange(railing);
        pieces.AddRange(vines);
        if (Planks) LayPlanks(pieces);
        // Weathered as a ruin when the network's record enables weathering (StructureWear, the Structures.Weathered setting).
        if (weathered ?? StructureWear.Enabled(RoadRules.OfNetwork)) StairWear.Weather(pieces, run);
        return pieces;
    }

    /// <summary>A <see cref="Planks"/> kit's floors as its bridge's deck lays them (DvergrWoodBridge's planks): each row of its
    /// layout's floor pieces (its lanes side by side, level, the same heading) becomes <see cref="DvergrWoodBridge.Plank"/>s across
    /// the row's middle, <see cref="DvergrWoodBridge.PlankPitch"/> apart along it over the row's run, their tops its walking
    /// surface, alternating end for end.</summary>
    private void LayPlanks(List<StructurePiece> pieces)
    {
        var rows = new Dictionary<(int y, int yaw, int along), List<StructurePiece>>();
        foreach (StructurePiece p in pieces)
        {
            if (p.Kind != StructurePieceKind.StairFloor || p.Prefab != Floor) continue;
            Vector2 forward = StairLayout.Forward(p.YawDegrees);
            float along = forward.x * p.Position.x + forward.y * p.Position.z;
            var key = (Mathf.RoundToInt(p.Position.y * 100f), Mathf.RoundToInt(StairLayout.Wrap(p.YawDegrees)), Mathf.RoundToInt(along * 10f));
            if (!rows.TryGetValue(key, out List<StructurePiece>? row)) rows[key] = row = new List<StructurePiece>();
            row.Add(p);
        }
        foreach (List<StructurePiece> row in rows.Values)
        {
            Vector3 centre = new Vector3(0f, 0f, 0f);
            foreach (StructurePiece p in row) { centre += p.Position; pieces.Remove(p); }
            centre = centre * (1f / row.Count);
            StructurePiece first = row[0];
            Vector2 forward = StairLayout.Forward(first.YawDegrees);
            int planks = Mathf.Max(1, Mathf.RoundToInt(StairLayout.PieceRun / DvergrWoodBridge.PlankPitch));
            for (int j = 0; j < planks; j++)
            {
                Vector2 at = new Vector2(centre.x, centre.z) + forward * ((j + 0.5f) * DvergrWoodBridge.PlankPitch - StairLayout.PieceRun / 2f);
                pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairFloor, Prefab = Floor, Position = new Vector3(at.x, centre.y, at.y),
                    YawDegrees = j % 2 == 0 ? first.YawDegrees : StairLayout.Wrap(first.YawDegrees + 180f),
                    HealthFraction = first.HealthFraction,
                });
            }
        }
    }

    private static StructurePiece Copy(StructurePiece p) => new()
    {
        Kind = p.Kind, Prefab = p.Prefab, Position = p.Position,
        YawDegrees = p.YawDegrees, PitchDegrees = p.PitchDegrees, RollDegrees = p.RollDegrees,
        HealthFraction = p.HealthFraction, Cantilevered = p.Cantilevered, Sunk = p.Sunk, Railing = p.Railing,
    };

    /// <summary>Highest a flat run of any kit stands over the ground under it, on its columns: a short walkway joining
    /// stairs, crossing a valley within it level instead of down and up again; deeper, the staircase climbs or goes round,
    /// and a valley wants a bridge. Low, so a walkway keeps the support players build on it with: stone loses all its
    /// support sideways and black marble half, so a tall column leaves its top nearly unsupported.</summary>
    public const float WalkwayCap = 5f;

    public static readonly StairKit Stone = new(1, "stone", BridgeLayout.StoneStairPrefab, BridgeLayout.StoneFloorPrefab, 0.5f, 1f,
        new[] { new FillerKind("stone_wall_2x1", 2f, 1f), new FillerKind("stone_wall_1x1", 1f, 1f), new FillerKind(BridgeLayout.StoneFloorPrefab, 2f, 2f) },
        wallStretcher: "stone_wall_2x1", wallHeader: "stone_wall_1x1", walled: true, archSpanPrefab: BridgeLayout.StoneArchPrefab);

    /// <summary>Mistlands. Every piece here is a 1 m thick block like stone's, railed in the stepped black marble parapet
    /// (<see cref="RailingKind.Parapet"/>) for standalone staircases and viaduct deck flights alike. Number 6 and the name
    /// "blackmarbleparapet" are reserved and never reused.</summary>
    public static readonly StairKit BlackMarble = new(2, "blackmarble", DvergrViaduct.StepPrefab, "blackmarble_floor", 0.5f, 1f,
        new[] { new FillerKind("blackmarble_2x1x1", 2f, 1f), new FillerKind("blackmarble_1x1", 1f, 1f), new FillerKind("blackmarble_floor", 2f, 2f) },
        wallStretcher: "blackmarble_2x1x1", wallHeader: "blackmarble_1x1", cornices: true, vines: true,
        railing: RailingKind.Parapet, parapetSlope: StairRailing.ParapetPrefab, parapetCap: StairRailing.ParapetCapPrefab,
        parapetCourse: StairRailing.ParapetCoursePrefab, parapetHalfCourse: StairRailing.ParapetHalfCoursePrefab,
        archSpanPrefab: DvergrViaduct.Arch);

    /// <summary>Dev only (the 4 m staircase gallery, <see cref="StairGallery"/>): black marble walled as stone is, its walls
    /// of its own 2x1x1 and 1x1 blocks, up to <see cref="StairSupport.WallHeight"/>, and held by its cornices higher. Not in
    /// <see cref="All"/>: no staircase of the network is laid in it and none is saved (number 0 names no kit).</summary>
    internal static readonly StairKit BlackMarbleWalls = new(0, "blackmarble-walls", DvergrViaduct.StepPrefab, "blackmarble_floor", 0.5f, 1f,
        BlackMarble.Fillers, wallStretcher: "blackmarble_2x1x1", wallHeader: "blackmarble_1x1", cornices: true, walled: true, vines: true,
        railing: RailingKind.Parapet, parapetSlope: StairRailing.ParapetPrefab, parapetCap: StairRailing.ParapetCapPrefab,
        parapetCourse: StairRailing.ParapetCoursePrefab, parapetHalfCourse: StairRailing.ParapetHalfCoursePrefab,
        archSpanPrefab: DvergrViaduct.Arch);

    /// <summary>The wooden bridges' own stair kit (the railed kits, WoodRail and WoodBraced, and their fords' spans): the bridge's
    /// end step (<see cref="BridgeLayout.StairPrefab"/>), its deck's floor (<see cref="BridgeLayout.DeckPrefab"/>, a 2 x 2 m top
    /// floor), railed, each piece over the ground on a column of the bridge's posts (<see cref="BridgeLayout.PostPrefab"/>). Laid
    /// only where a wooden bridge's end steps up meet the road (StructureEnds.ShortFlight). Sizes as measured
    /// (<see cref="BuriedPieces.DataOf"/>). Number 3 and the name "wood" are reserved (a record naming them is left unread,
    /// UnreadRecordTests): never reused.</summary>
    public static readonly StairKit Wood = new(5, "wooden", BridgeLayout.StairPrefab, BridgeLayout.DeckPrefab,
        MeasuredTop(BridgeLayout.DeckPrefab), MeasuredThickness(BridgeLayout.DeckPrefab),
        new[] { new FillerKind(BridgeLayout.DeckPrefab, 2f, 2f) },
        post: BridgeLayout.PostPrefab, postSegment: BridgeLayout.PostSegment);

    /// <summary>The Dvergr wood bridge's own stair kit: its stair (<see cref="DvergrWoodBridge.StairPrefab"/>), no railing, a
    /// column of its piles (<see cref="DvergrWoodBridge.Pile"/>) under every second stair and every floor over the ground, as its
    /// deck's bents stand, and its deck's planks as the top floor (<see cref="Planks"/>). Laid only where a Dvergr wood bridge's end
    /// steps up meet the road, as <see cref="Wood"/>. Sizes as measured.</summary>
    public static readonly StairKit DvergrWood = new(4, "dvergrwood", DvergrWoodBridge.StairPrefab, DvergrWoodBridge.Plank,
        MeasuredTop(DvergrWoodBridge.Plank), MeasuredThickness(DvergrWoodBridge.Plank),
        new[] { new FillerKind(DvergrWoodBridge.Plank, 2f, 2f) },
        post: DvergrWoodBridge.Pile, postSegment: MeasuredHeight(DvergrWoodBridge.Pile), postEvery: 2, railing: RailingKind.None, planks: true);

    private static BuriedPieces.Measured MeasuredOf(string prefab) =>
        BuriedPieces.DataOf(prefab, out BuriedPieces.Measured data) ? data : throw new InvalidOperationException($"no measured data for {prefab}");
    private static float MeasuredTop(string prefab) => MeasuredOf(prefab).Max.y;
    private static float MeasuredThickness(string prefab) => MeasuredOf(prefab).Max.y - MeasuredOf(prefab).Min.y;
    private static float MeasuredHeight(string prefab) => MeasuredThickness(prefab);

    /// <summary>Custom parametric staircase kit (<see cref="Kind.Custom"/>, registered via <see cref="StairKitApi"/>).
    /// Number 7 and name "custom" are persisted cleanly in <see cref="StairStructures"/> and <see cref="BuiltStairs"/>
    /// without altering existing Stone (1), BlackMarble (2), DvergrWood (4), Wood (5), or reserved (3, 6) numbers.</summary>
    public static readonly StairKit Custom = new(7, "custom", BridgeLayout.StoneStairPrefab, BridgeLayout.StoneFloorPrefab, 0.5f, 1f,
        Stone.Fillers, wallStretcher: "stone_wall_2x1", wallHeader: "stone_wall_1x1", walled: true, archSpanPrefab: BridgeLayout.StoneArchPrefab);

    /// <summary>The kits a road's own staircases are searched and laid in (stone, black marble), the share rule's (<see cref="ForPlaces"/>).</summary>
    internal static readonly StairKit[] All = { Stone, BlackMarble };

    /// <summary>The wooden bridges' own stair kits (<see cref="Wood"/>, <see cref="DvergrWood"/>), laid only at their ends'
    /// steps up; read back by number and name as every kit is (<see cref="Numbered"/>, <see cref="Named"/>).</summary>
    internal static readonly StairKit[] Wooden = { Wood, DvergrWood };

    /// <summary>Whether this is one of the <see cref="Wooden"/> kits.</summary>
    internal bool IsWooden => Post != null;

    /// <summary>The walking surface of a floor piece over its origin, by the kit its prefab names (stone and black marble
    /// floors stand half a metre under their surface): the one owner every caller asks.</summary>
    public static float FloorTopOf(string prefab) => OfPrefab(prefab).FloorTop;

    /// <summary>The kit with this record number (<see cref="Number"/>), null for none this build has.</summary>
    public static StairKit? Numbered(int number) =>
        number == Custom.Number ? Custom : Array.Find(All, k => k.Number == number) ?? Array.Find(Wooden, k => k.Number == number);

    public static StairKit? Named(string name) => name switch
    {
        "stone" => Stone,
        "blackmarble" or "marble" => BlackMarble,
        "wooden" => Wood,
        "dvergrwood" => DvergrWood,
        "custom" => Custom,
        _ => null,
    };

    /// <summary>The kit named <paramref name="name"/>; stone for none: the one default every caller reads. The one owner of structure kit by biome (docs/OWNERS.md).</summary>
    public static StairKit Of(string name) => Named(name) ?? Stone;

    /// <summary>The kit a piece's prefab names (the part before its first underscore: a wooden kit's pieces "wood" and "dvergrprops", never its
    /// record name, which a reserved record name "wood" also spells); stone for none. Kept by prefab: asked of every piece read.</summary>
    public static StairKit OfPrefab(string prefab) => s_ofPrefab.TryGetValue(prefab, out StairKit? known) ? known : s_ofPrefab[prefab] = prefab.Split('_')[0] switch
    {
        "wood" => Wood,
        "dvergrprops" => DvergrWood,
        var prefix => Of(prefix),
    };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, StairKit> s_ofPrefab = new();

    /// <summary>Where the black-marble and Dvergr kits belong: the Mistlands. Read by the share rule (RoadBiome.Leans)
    /// for staircases and bridges.</summary>
    public static bool MistlandsKitBelongs(Heightmap.Biome biome) => RoadRules.For(biome).MistlandsKits;

    /// <summary>Where a stone bridge belongs over a wooden one: outside the Meadows (RoadBiome.Leans).</summary>
    public static bool StoneOverWoodBelongs(Heightmap.Biome biome) => RoadRules.For(biome).StoneOverWood;

    /// <summary>
    /// The kit for a staircase over <paramref name="line"/>, sampled every 2 m: black marble where at
    /// least RoadBiome.Share of it is in the Mistlands, stone otherwise. Before a staircase is laid this is
    /// a guess from the line it is expected to take (its road, or its ends); the kit it is built in is the one its own
    /// pieces stand in (<see cref="ForPlan"/>).
    /// </summary>
    public static StairKit ForLine(IReadOnlyList<Vector2> line, Func<float, float, Heightmap.Biome> biomeAt) =>
        RoadBiome.LeansAlong(line, biomeAt, MistlandsKitBelongs) ? BlackMarble : Stone;

    /// <summary>
    /// The kit a laid staircase is built in: the one its walked pieces (stairs, floors, fillers) stand in by
    /// <see cref="ForPlaces"/>. Its road's line is no measure of that: a layout that finds its own way between its ends
    /// may leave it. The staircase from (-9344, -792) to (-9224, -792) turned south at (-9253, -804) through Black
    /// Forest and Mountain and came out black marble (none of it in the Mistlands), though
    /// the game's biome along the straight line between its ends is a quarter Mistlands: a band at the Mistlands' edge,
    /// wider to the north-west, which its road's line had to cross for longer to make it so.
    /// </summary>
    public static StairKit ForPlan(StairPlan plan, Func<float, float, Heightmap.Biome> biomeAt)
    {
        var walked = new List<Vector2>();
        foreach (StairPiece p in plan.Pieces)
            if (p.Kind != StairPieceKind.Support) walked.Add(new Vector2(p.Position.x, p.Position.z));
        return ForPlaces(walked, biomeAt);
    }

    /// <summary>The one rule: black marble where at least RoadBiome.Share of <paramref name="places"/> are in
    /// the Mistlands, stone otherwise (and for none).</summary>
    private static StairKit ForPlaces(IReadOnlyList<Vector2> places, Func<float, float, Heightmap.Biome> biomeAt) =>
        InMistlands(places, biomeAt) ? BlackMarble : Stone;

    /// <summary>"This structure is Mistlands": at least RoadBiome.Share of
    /// <paramref name="places"/> (a staircase's walked pieces, a bridge's length) are in the Mistlands; none are not. The one owner of structure kit by biome (docs/OWNERS.md).</summary>
    public static bool InMistlands(IReadOnlyList<Vector2> places, Func<float, float, Heightmap.Biome> biomeAt) =>
        RoadBiome.Leans(places, biomeAt, MistlandsKitBelongs);
}
