using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Which objects clip the road surface around a point, and - when asked to -
/// clear the natural boulders among them. The overlap test is the road's
/// clearance standing on the loaded road surface (a box of solid-paint width
/// and player height, <see cref="RockClearances"/>) against real collider
/// geometry, never a centre radius or a bounding box. Driven by
/// <see cref="RoadRockClearing"/>.
/// </summary>
public static partial class RoadRockProbe
{
    /// <summary>
    /// The automatic pass round <paramref name="centre"/>, the one owner of its options: applied, outside location areas, the
    /// Mistlands' rocks and cliffs as <see cref="RoadRockPolicy.PassClearsMistlandsRocks"/> and
    /// <see cref="RoadRockPolicy.PassClearsMistlandsCliffs"/> say, each rock carved
    /// (<see cref="RoadRockCarve"/>), an ore deposit like any other. The client's pass (RoadRockClearing) and the server's bake (ServerTerrainBake)
    /// both run it. <paramref name="deferCarves"/> and <paramref name="clearedCount"/>: as <see cref="Run"/>.
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static void RunPass(Vector3 centre, float radius, List<PendingCarve>? deferCarves, out int clearedCount, RoadRules rules) =>
        Run(centre, radius, mist: RoadRockPolicy.PassClearsMistlandsRocks, cliffs: RoadRockPolicy.PassClearsMistlandsCliffs,
            deferCarves, out clearedCount, rules);

    private static HashSet<string>? s_natural;
    private static (ZoneSystem? zs, int count, bool mist, bool cliffs) s_naturalKey;

    /// <summary>The world's own vegetation that counts as a rock, built once per world and option set.</summary>
    private static HashSet<string> NaturalRocks(bool mist, bool cliffs)
    {
        var key = (ZoneSystem.instance, ZoneSystem.instance.m_vegetation.Count, mist, cliffs);
        if (s_natural != null && s_naturalKey.zs == key.instance && s_naturalKey.count == key.Count &&
            s_naturalKey.mist == mist && s_naturalKey.cliffs == cliffs) return s_natural;
        var natural = new HashSet<string>();
        foreach (var veg in ZoneSystem.instance.m_vegetation)
            if (veg.m_enable && veg.m_prefab != null && (RoadRockPolicy.IsNaturalBoulder(veg.m_prefab.name) ||
                    RoadRockPolicy.IsMistlandsRock(veg.m_prefab.name, mist, cliffs)))
                natural.Add(veg.m_prefab.name);
        s_naturalKey = (ZoneSystem.instance, ZoneSystem.instance.m_vegetation.Count, mist, cliffs);
        return s_natural = natural;
    }

    /// <summary>Reused by every overlap query: the probe asks one per road point.</summary>
    private static Collider[] s_overlap = new Collider[256];
    private static int s_candidateMask;

    /// <summary>
    /// Layers a rock can be on: everything but the ones that only ever hold
    /// terrain, water, characters, loose items, leaves or effects. Objects on
    /// those were never cleared (terrain and players were skipped outright,
    /// the rest judged "keep"), so leaving them out changes no verdict and
    /// saves judging them.
    /// </summary>
    private static int CandidateMask
    {
        get
        {
            if (s_candidateMask == 0)
                s_candidateMask = ~LayerMask.GetMask("terrain", "character", "character_net", "character_ghost", "character_noenv",
                    "Water", "WaterVolume", "item", "viewblock", "effect", "UI", "hitbox", "smoke", "weapon");
            return s_candidateMask;
        }
    }

    /// <summary>
    /// The probe, reporting how many objects were cleared (<paramref name="clearedCount"/>). A clearable rock loses only its
    /// chunks in the road (<see cref="RoadRockCarve"/>); a rock with no chunks is removed whole, an ore deposit too. A rock through
    /// a deck goes whole, whatever the road's rule (<see cref="RoadRockPolicy.HowTaken"/>). The item
    /// drops near the probe are counted before and after, and any rise is reported and logged as a warning.
    /// With the carves left for later: every rock the pass would carve goes into
    /// <paramref name="deferCarves"/> instead (<see cref="PendingCarve"/>), for the caller to apply over the following
    /// frames (<see cref="CarveDeferred"/>); whole removals and keeps are done now. Null: carved now, as before.
    /// <paramref name="clearedCount"/> then counts the rocks removed whole only.
    /// </summary>
    public static void Run(Vector3 centre, float radius, bool mist, bool cliffs,
        List<PendingCarve>? deferCarves, out int clearedCount, RoadRules rules)
    {
        clearedCount = 0;
        long passStarted = DevBuild.Began;
        try { RunTimed(centre, radius, mist, cliffs, deferCarves, out clearedCount, rules); }
        finally { RoadRockStats.EndPass(passStarted); }
    }

    /// <summary>A rock a pass judged for carving, carved later (<see cref="CarveDeferred"/>): the rock and the pass's
    /// line for it.</summary>
    public readonly struct PendingCarve
    {
        public readonly GameObject Root;
        public readonly string Line;
        /// <summary>The rock stands in a Location's area (RoadRockHit.InLocationArea): for the carve (RoadRockCarve.Carve).</summary>
        public readonly bool InLocationArea;
        /// <summary>A viaduct pier's rock (RoadRockHit.Structure): carved, never removed whole.</summary>
        public readonly bool Structure;
        /// <summary>Its far side reaches a zone explored before the network (RoadRockHit.FarSideInOldLand): carved, never removed whole.</summary>
        public readonly bool FarSideInOldLand;
        public PendingCarve(GameObject root, string line, bool inLocationArea = false, bool structure = false, bool farSideInOldLand = false)
        { Root = root; Line = line; InLocationArea = inLocationArea; Structure = structure; FarSideInOldLand = farSideInOldLand; }
    }

    /// <summary>What became of a carve applied after its pass.</summary>
    public enum DeferredOutcome { Carved, RemovedWhole, Kept, Skipped }

    /// <summary>
    /// Apply one carve a pass left for later. The rock may have gone since (its zone unloaded: ZNetScene.RemoveObjects
    /// resets and destroys an instance whose sector left the area, between frames, never inside a carve), or passed to
    /// another peer: then it is skipped, untouched, and its zone is looked at again.
    /// </summary>
    public static DeferredOutcome CarveDeferred(PendingCarve pending, RoadRules rules)
    {
        GameObject root = pending.Root;
        if (root == null || !root.activeInHierarchy) return DeferredOutcome.Skipped;
        var view = root.GetComponent<ZNetView>();
        if (view == null || !view.IsValid() || !view.IsOwner()) return DeferredOutcome.Skipped;
        var (carved, removed, refused) = CarveOne(root, pending.Line, rules, pending.InLocationArea, pending.Structure, pending.FarSideInOldLand);
        return carved > 0 ? DeferredOutcome.Carved : removed > 0 ? DeferredOutcome.RemovedWhole :
            refused ? DeferredOutcome.Skipped : DeferredOutcome.Kept;
    }

    /// <summary>How far round a pass's centre its item drops are counted: its reach plus the largest rock's.</summary>
    internal static float DropRadius(float radius) => radius + 30f;

    /// <summary>Road points the last pass skipped because their ground is not known (RoadRockCarve.GroundReader: inside a location whose ground is not read yet).</summary>
    internal static int LastGroundMisses;

    /// <summary>Kept rocks and rocks left untouched, already logged: the pass over loaded zones revisits a zone.</summary>
    private static readonly HashSet<string> s_reported = new HashSet<string>();

    /// <summary>A rock the pass judged and left: logged once, so a rock in the road is never silent.</summary>
    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    private static void LogOnce(string line)
    {
        if (s_reported.Count > 4096) s_reported.Clear();
        if (s_reported.Add(line)) Log(line);
    }

    /// <summary>What the last pass did, in a line for a developer.</summary>
    internal static string LastSaid = "";

    private static void RunTimed(Vector3 centre, float radius, bool mist, bool cliffs,
        List<PendingCarve>? deferCarves, out int clearedCount, RoadRules rules)
    {
        clearedCount = 0;
        LastGroundMisses = 0;
        LastNotOwner = 0;
        LastUnowned = 0;
        if (!RoadSpatialGrid.IsInitialized || ZoneSystem.instance == null || ZNetScene.instance == null)
        { DevBuild.Note(ref LastSaid, "Error: world or road network not available"); return; }

        var natural = NaturalRocks(mist, cliffs);

        var hits = new Dictionary<GameObject, RoadRockHit>();
        var otherZone = new HashSet<GameObject>();
        long lookup = DevBuild.Began;
        // The boxes a walker needs clear here, roads', decks' and staircases' alike: the one owner, which the carve reads too.
        var boxes = RockClearances.Near(centre, radius, new RoadRockCarve.GroundReader().At, out LastGroundMisses);
        DevBuild.AddTime(ref RoadRockStats.LookupTicks, lookup);
        var onDeck = new HashSet<GameObject>();
        DevBuild.Add(ref RoadRockStats.Points, boxes.Count);
        int probed = boxes.Count;
        foreach (var box in boxes)
        {
            foreach (var root in Judge(box, mist, cliffs, natural, hits, otherZone, box.KeepsLocationRocks))
            {
                if (box.WholeOnly) onDeck.Add(root);
            }
        }

        string outcome = Apply(hits, onDeck, deferCarves, centre, radius, out clearedCount, rules);
        DevBuild.Note(ref LastSaid, System.FormattableString.Invariant(
            $"Road rocks: {probed} road points probed within {radius:F0} m{(LastGroundMisses > 0 ? $", {LastGroundMisses} on ground not known yet skipped" : "")}{(otherZone.Count > 0 ? $"; {otherZone.Count} object(s) of other zones passed over" : "")}, {hits.Count} object(s) clip the road surface{outcome}"));
    }

    /// <summary>A rock in the way of a road that is planned, and whether building it takes the rock.</summary>
    internal readonly record struct Met(GameObject Rock, bool Taken)
    {
#if DEBUG
        /// <summary>What is said of it.</summary>
        internal string Said { get; init; } = "";
#endif
    }

    /// <summary>Looks which rocks some boxes meet of what is loaded now, a box at a time, judged as the pass will once the road is built (<see cref="RunPass"/>) and left as
    /// they are, whoever owns them now (<see cref="RoadRockPolicy.LeftToItsOwner"/> is the pass's to ask).</summary>
    internal sealed class Looking
    {
        private const bool Mist = RoadRockPolicy.PassClearsMistlandsRocks, Cliffs = RoadRockPolicy.PassClearsMistlandsCliffs;
        private readonly IReadOnlyList<RockClearance> m_boxes;
        private readonly HashSet<Vector2s>? m_opened;
        private readonly Dictionary<GameObject, RoadRockHit> m_hits = new();
        private readonly HashSet<GameObject> m_otherZone = new(), m_onDeck = new();
        private HashSet<string>? m_natural;
        private int m_next;

        /// <summary><paramref name="opened"/>: the zones the road opens to the network.</summary>
        internal Looking(IReadOnlyList<RockClearance> boxes, HashSet<Vector2s>? opened) => (m_boxes, m_opened) = (boxes, opened);

        /// <summary>Looks in the next box; false where there is none left.</summary>
        internal bool Next()
        {
            if (m_next >= m_boxes.Count || ZoneSystem.instance == null || ZNetScene.instance == null) return false;
            m_natural ??= NaturalRocks(Mist, Cliffs);
            RockClearance box = m_boxes[m_next++];
            foreach (GameObject root in Judge(box, Mist, Cliffs, m_natural, m_hits, m_otherZone, box.KeepsLocationRocks, m_opened))
                if (box.WholeOnly) m_onDeck.Add(root);
            return true;
        }

        /// <summary>The rocks met so far that still stand.</summary>
        internal List<Met> Found()
        {
            var met = new List<Met>();
            foreach (var kv in m_hits)
            {
                RoadRockHit hit = kv.Value;
                if (kv.Key == null) continue;
                // Another rock, an ore's or a Location's, is in the way as well; a tree, a piece or a creature is no rock.
                if (!hit.Listed && !hit.Clears && !LocationRock.OwnRockName(hit.Name) && kv.Key.GetComponentInChildren<MineRock>() == null
                    && kv.Key.GetComponentInChildren<MineRock5>() == null) continue;
                bool taken = hit.Decided(m_onDeck.Contains(kv.Key), kv.Key.GetComponent<ZNetView>() != null).taking != RoadRockPolicy.Taking.Keep;
#if DEBUG
                Vector3 at = kv.Key.transform.position;
                met.Add(new Met(kv.Key, taken) { Said = System.FormattableString.Invariant($"{hit.Name} at ({at.x:F1},{at.y:F1},{at.z:F1}) size {hit.Size:F1} m -> {(taken ? hit.Verdict : "stays: " + hit.Verdict)}") });
#else
                met.Add(new Met(kv.Key, taken));
#endif
            }
            return met;
        }
    }

    /// <summary>Whether a rock in a location area is kept on an approach to the location, as planning keeps it
    /// (<see cref="LocationRock.KeptAt"/>, the rock's box as the reader makes it): a large one
    /// (<see cref="LocationRock.LargeRock"/> or more across), any round its mouth (inside its exterior
    /// radius), or any at a
    /// location that keeps every rock (<see cref="LocationRock.KeepsEveryRock"/>: Hildir's cave). Small
    /// ones further out are cleared out of the way, and a boulder that is not one of the location's
    /// parts (<see cref="LocationPrefabLevelling.IsPart"/>) is any road's. <paramref name="why"/>:
    /// what made it the location's own, for the verdict.</summary>
    private static bool KeptOnApproach(GameObject root, out string why)
    {
        Vector3 at = root.transform.position;
        Location? location = Location.GetLocation(at, checkDungeons: false);
        why = "";
        // No location round it: not one of a location's parts, though it stands in a protected area that
        // reaches further than the location itself. Kept for being large, a 55 m rock1_mountain beside
        // a frost cave's approach was left whole over its steps (MountainCave02 -2560,1536:
        // rocks not part of the prefab are fair game to clear).
        if (location == null) return false;
        var view = root.GetComponent<ZNetView>();
        var zdo = view != null && view.IsValid() ? view.GetZDO() : null;
        // Its prefab as the rock pass names it (RoadRockCarve.Prefab, from its ZDO): a fractured rock's object is renamed.
        GameObject? prefab = RoadRockCarve.Prefab(root, view);
        if (prefab == null) return false;
        // A boulder of the world's in the location's footprint, not one of its parts (of its own prefab, where one stands): as on any
        // road. Asked as the bake asks it, at the location's saved placement, its prefab replayed once a session where its parts are
        // not known yet (a network loaded, not planned, this session); kept as before only where the prefab cannot be read.
        bool? part = PlacedLocationReader.PartOfPlaced(Utils.GetPrefabName(location.gameObject), location.transform.position, at,
            prefab.name.GetStableHashCode());
        if (part == false) return false;
        string kind = part == true ? "one of its parts" : "its parts not readable";
        // The box planning reads (a location's rocks saved with it, PlacedLocationReader.LocationRocks), of this rock as it stands, and
        // the one rule planning asks of it (LocationRock.KeptAt): the same size, the same middle.
        LocationRock box = LocationRock.Of(at, root.transform.rotation, (zdo != null ? PlacedLocationReader.SavedScale(zdo) : null) ?? Vector3.one,
            PlacedLocationReader.LocalBox(prefab), prefab.name);
        var centre = new Vector2(location.transform.position.x, location.transform.position.z);
        if (!box.KeptAt(centre, PlacedLocationReader.RockRadius(centre), PlacedLocationReader.KeepsEveryRock(centre), out string reason)) return false;
        why = kind + ", " + reason;
        return true;
    }

    /// <summary>Why a rock is kept on an approach to its location (<see cref="KeptOnApproach"/>), or null.</summary>
    private static string? KeptOnApproachWhy(GameObject root) => KeptOnApproach(root, out string why) ? why : null;
    private static readonly System.Func<GameObject, string?> s_keptOnApproachWhy = KeptOnApproachWhy;

    /// <summary>Objects the last run kept because another peer owns them, nobody does yet, or their network view is not valid now: the zone is not done
    /// until they are judged by their owner.</summary>
    internal static int LastNotOwner;

    /// <summary>Objects the last run kept because nobody owns them outside the active area
    /// (RoadRockPolicy.OwnedOnlyOnceNearer): the zone waits for the player's zone to change.</summary>
    internal static int LastUnowned;

    private static Collider[] s_column = new Collider[64];
    private static readonly List<Collider> s_onEitherGround = new List<Collider>();
    private static int s_stakeMask;
    private static ZNetScene? s_stakeMaskScene;

    /// <summary>The layers a Location's snapping stakes (LocationRock.ClearedOnEitherGround) stand on, read from the game's own
    /// prefabs once per scene: the column query (<see cref="SnappedStakesIn"/>) asks only those.</summary>
    private static int StakeMask
    {
        get
        {
            if (s_stakeMaskScene == ZNetScene.instance) return s_stakeMask;
            int mask = 0;
            foreach (GameObject prefab in ZNetScene.instance.m_prefabs)
            {
                if (prefab == null || !LocationRock.ClearedOnEitherGround(prefab.name, prefab.GetComponent<SnapToGround>() != null)) continue;
                foreach (Collider part in prefab.GetComponentsInChildren<Collider>(true)) mask |= 1 << part.gameObject.layer;
            }
            s_stakeMaskScene = ZNetScene.instance;
            return s_stakeMask = mask & CandidateMask;
        }
    }

    /// <summary>The colliders of a Location's snapping stakes (LocationRock.ClearedOnEitherGround: a SnapToGround on the object,
    /// the stakes' prefab name) in <paramref name="column"/>, a box's footprint between the levelled and the unlevelled ground (<see cref="RockClearance.Column"/>).
    /// Reused between calls.</summary>
    private static List<Collider> SnappedStakesIn(RockClearance column)
    {
        s_onEitherGround.Clear();
        int mask = StakeMask;
        if (mask == 0) return s_onEitherGround;
        int count = Physics.OverlapBoxNonAlloc(column.Centre, column.Half, s_column, column.Turn, mask, QueryTriggerInteraction.Ignore);
        if (count == s_column.Length)
        {
            s_column = Physics.OverlapBox(column.Centre, column.Half, column.Turn, mask, QueryTriggerInteraction.Ignore);
            count = s_column.Length;
        }
        for (int c = 0; c < count; c++)
        {
            Collider collider = s_column[c];
            if (collider == null) continue;
            var view = collider.GetComponentInParent<ZNetView>();
            if (view == null || !LocationRock.ClearedOnEitherGround(RoadRockCarve.PrefabName(view.gameObject, view),
                    view.GetComponent<SnapToGround>() != null)) continue;
            s_onEitherGround.Add(collider);
        }
        return s_onEitherGround;
    }

    private static readonly List<Collider> s_inBox = new List<Collider>();
    private static readonly List<Collider> s_candidates = new List<Collider>();

    /// <summary>The colliders in <paramref name="box"/> on the candidate layers (<paramref name="stakesOnly"/> false), or a
    /// Location's snapping stakes in it (true: <see cref="SnappedStakesIn"/>, asked of a box's column). Reused between calls.</summary>
    private static List<Collider> Query(RockClearance box, bool stakesOnly)
    {
        if (stakesOnly) return SnappedStakesIn(box);
        int count = Physics.OverlapBoxNonAlloc(box.Centre, box.Half, s_overlap, box.Turn, CandidateMask, QueryTriggerInteraction.Ignore);
        if (count == s_overlap.Length)
        {
            // A full buffer may have dropped some: ask again with room for all.
            s_overlap = Physics.OverlapBox(box.Centre, box.Half, box.Turn, CandidateMask, QueryTriggerInteraction.Ignore);
            count = s_overlap.Length;
        }
        s_inBox.Clear();
        for (int c = 0; c < count; c++) s_inBox.Add(s_overlap[c]);
        return s_inBox;
    }
    private static readonly System.Func<RockClearance, bool, List<Collider>> s_query = Query;
    private static readonly RockClearances.GroundsAt s_grounds = PlacedLocations.GroundsAt;

    /// <summary>
    /// Which objects stand in one clearance box, each judged once (into
    /// <paramref name="hits"/>) by the clearing policy. Returns the objects the
    /// box touched, judged now or before, so a caller can note where.
    /// <paramref name="keepLocationRocks"/>: the box is an approach to a location (a staircase to its
    /// landing, a road onto it), and a rock in a location area is the location's own: kept, whatever
    /// another box decided. A Location's snapping stakes are looked for in its footprint between the levelled and the unlevelled ground
    /// (<see cref="SnappedStakesIn"/>).
    /// </summary>
    private static List<GameObject> Judge(RockClearance box, bool mist, bool cliffs,
        HashSet<string> natural, Dictionary<GameObject, RoadRockHit> hits, HashSet<GameObject> otherZone, bool keepLocationRocks = false, HashSet<Vector2s>? opened = null)
    {
        var touchedHere = new List<GameObject>();
        long t = DevBuild.Began;
        // The box's own colliders, and a Location's snapping stakes in its column (Candidates).
        Candidates(box, s_grounds, s_query, s_candidates);
        DevBuild.AddTime(ref RoadRockStats.QueryTicks, t);
        DevBuild.Add(ref RoadRockStats.Queries);
        DevBuild.Add(ref RoadRockStats.Colliders, s_inBox.Count);
        for (int c = 0; c < s_candidates.Count; c++)
        {
            var collider = s_candidates[c];
            if (collider == null || collider.GetComponentInParent<Heightmap>() != null) continue;
            // The object a player would call "the rock": the nearest
            // ancestor with a network view, else the collider's root.
            var view = collider.GetComponentInParent<ZNetView>();
            GameObject root = view != null ? view.gameObject : collider.transform.root.gameObject;
            if (root.GetComponent<Player>() != null) continue;
            // Generating a zone for a remote peer: only that zone's own
            // objects. Several zones can be generated in one frame, and
            // the previous one's are only destroyed at the end of it, so
            // they are still here, and were found and cleared twice.
            if (RoadRockCarve.GhostSpawned != null && !RoadRockCarve.GhostSpawned.Contains(root)) { otherZone.Add(root); continue; }
            touchedHere.Add(root);
            if (hits.TryGetValue(root, out RoadRockHit before))
            {
                hits[root] = before.Revisited(keepLocationRocks, root, s_keptOnApproachWhy);
                continue;
            }
            // A rock rooted in a zone explored before the road network is left whole, even when a neighbouring zone's pass
            // reaches it; one rooted in a new zone whose far side reaches such a zone is its root zone's: carved, never
            // removed whole, nothing of it taken there (RoadRockPolicy.OldLandOf).
            Bounds body = new Bounds(root.transform.position, Vector3.zero);
            foreach (var part in root.GetComponentsInChildren<Collider>()) body.Encapsulate(part.bounds);
            RoadRockPolicy.OldLand oldLand = RoadRockPolicy.OldLandOf(root.transform.position, body.min, body.max, opened);
            hits[root] = RoadRockHit.ByOldLand(oldLand, root.name,
                () => RoadRockPolicy.IsClearableRock(RoadRockCarve.PrefabName(root, view), RoadRockCarve.FracturedFrom()),
                () => JudgeOne(root, view, mist, cliffs, natural, keepLocationRocks));
        }
        return touchedHere;
    }

    /// <summary>One rock, the first time a box meets it, by the clearing rules (<see cref="RoadRockHit.Judged"/>).</summary>
    private static RoadRockHit JudgeOne(GameObject root, ZNetView? view, bool mist, bool cliffs, HashSet<string> natural, bool keepLocationRocks)
    {
        long judging = DevBuild.Began;
        DevBuild.Add(ref RoadRockStats.Judged);
        // A fractured rock's GameObject is renamed by MineRock5.Awake
        // ("___MineRock5 m_meshFilter"), so read the prefab from the ZDO.
        string name = RoadRockCarve.PrefabName(root, view);
        // Two kinds of protection, kept apart: an object that BELONGS to a
        // location is never touched; an object merely standing inside a
        // location's protected area is kept unless the road is carved through it.
        bool locationChild = root.GetComponentInParent<Location>() != null;
        bool inLocationArea = false;
        float size = RoadRockCarve.SurvivingSize(root);
        foreach (var part in root.GetComponentsInChildren<Collider>())
        {
            var b = part.bounds;
            if (RoadLocationProtection.BlocksSegment(new Vector2(b.center.x, b.center.z), new Vector2(b.center.x, b.center.z),
                    new Vector2(b.extents.x, b.extents.z).magnitude, default)) inLocationArea = true;
        }
        // A Location's stakes (LocationRock.ClearedForAWay) count as a player's piece only where a player placed them.
        Piece? built = root.GetComponentInParent<Piece>();
        bool stakes = LocationRock.ClearedForAWay(name);
        bool piece = built != null && (!stakes || built.IsPlacedByPlayer());
        IReadOnlyList<string> policyNames = RoadRockPolicy.PolicyNames(name, RoadRockCarve.FracturedFrom());
        // The network's own rock (a viaduct pier's): a structure piece's marker on a rock, no Piece; its
        // fractured copy, once carved, too (the marker carried over, RoadRockCarve.Carve).
        bool structure = RoadRockPolicy.IsStructureRock(policyNames, built != null,
            view != null && view.IsValid() && view.GetZDO().GetInt(StructurePlans.MarkerHash) == 1);
        // Carving takes only what stands in the road's clearance, so a
        // location's protected area does not stop it: otherwise a 73 m boulder
        // was kept whole for one edge in an area, and chunks were left in
        // a road's last metres at a location. Parts of a location are still
        // never touched.
        string? keptOnApproach = inLocationArea && keepLocationRocks && !stakes ? KeptOnApproachWhy(root) : null;
        RoadRockHit hit = RoadRockHit.Judged(name, size, policyNames,
            natural, mist, cliffs, locationChild, inLocationArea, keptOnApproach,
            piece, view != null, view != null && view.IsValid(), structure);
        DevBuild.AddTime(ref RoadRockStats.JudgeTicks, judging);
        return hit;
    }

    /// <summary>
    /// Clear (or, dry, only list) the judged objects: carve or remove each
    /// boulder, log what changed and what was kept, and count item drops
    /// before and after. Returns the summary's outcome clause (a developer's build).
    /// </summary>
    private static string Apply(Dictionary<GameObject, RoadRockHit> hits, HashSet<GameObject> onDeck,
        List<PendingCarve>? deferCarves, Vector3 centre, float radius, out int clearedCount, RoadRules rules)
    {
        int cleared = 0, carved = 0, deferred = 0;
        // Drops are counted over the probe's reach plus the largest rock seen,
        // so a chunk dropping stone at the far side of a rock is still inside.
        float dropRadius = DropRadius(radius);
        int dropsBefore = RoadRockCarve.DropsNear(centre, dropRadius);
        foreach (var kv in hits)
        {
            Vector3 p = kv.Key.transform.position;
            RoadRockHit hit = kv.Value;
            ZNetView? view = kv.Key.GetComponent<ZNetView>();
            var (deck, taking, awaits) = hit.Decided(onDeck.Contains(kv.Key), view != null);
            bool notOurs = RoadRockPolicy.LeftToItsOwner(taking, view != null, view != null && view.IsOwner());
            // Its line, for a developer: made only in a build that logs it, as every line below.
            string line = !DevBuild.Built ? "" : System.FormattableString.Invariant(
                $"  {hit.Name} at ({p.x:F1},{p.y:F1},{p.z:F1}) size {hit.Size:F1} m -> {(notOurs ? "keep: not owner" : !deck ? hit.Verdict : hit.FarSideInOldLand ? "through a deck: carve; " + RoadRockPolicy.FarSideNote : "through a deck: remove whole")}");
            if (notOurs)
            {
                // Nobody's outside the active area is not another peer's: the zone waits for the player's zone.
                ZDO? zdo = view!.IsValid() ? view.GetZDO() : null;
                if (zdo != null && RoadRockPolicy.OwnedOnlyOnceNearer(zdo.GetOwner(), !ZNetScene.OutsideActiveArea(p, RoadRockClearing.PlayerZone()))) LastUnowned++;
                else LastNotOwner++;
            }
            else if (awaits) LastNotOwner++;
            switch (notOurs ? RoadRockPolicy.Taking.Keep : taking)
            {
                case RoadRockPolicy.Taking.Carve:
                    if (deferCarves != null)
                    {
                        // Carved over the next frames (a carve is ~18 ms of the main thread): no carve below this
                        // pass sees another's result, and none needs to (each takes only its own rock's chunks).
                        deferCarves.Add(new PendingCarve(kv.Key, line, hit.InLocationArea, hit.Structure, hit.FarSideInOldLand));
                        deferred++;
                        continue;
                    }
                    var (c, r, refused) = CarveOne(kv.Key, line, rules, hit.InLocationArea, hit.Structure, hit.FarSideInOldLand);
                    carved += c;
                    cleared += r;
                    if (refused) LastNotOwner++;
                    continue;
                case RoadRockPolicy.Taking.RemoveWhole:
                    if (DevBuild.Built && !deck && !hit.LocationStakes && RoadRockPolicy.CarveRemovesWhole(hit.Size))
                        line += System.FormattableString.Invariant($"; small rock (under {RoadRockPolicy.CarveMinSize:F0} m): whole");
                    cleared += RemoveWhole(kv.Key, line);
                    continue;
            }
            // A listed rock kept in the road (location part, owner, biome, a
            // partial block) says why, once.
            if (hit.Listed) LogOnce("Road rocks:" + line);
        }
        clearedCount = cleared + carved;
        int dropsAfter = RoadRockCarve.DropsNear(centre, dropRadius);
        WarnIfDropsRose(centre, dropsBefore, dropsAfter);
        return !DevBuild.Built ? "" : $", carved {carved}, removed {cleared} whole{(deferred > 0 ? $", {deferred} to carve over the next frames" : "")}; item drops within {dropRadius:F0} m: {dropsBefore} before, {dropsAfter} after";
    }

    /// <summary>The "no materials left behind" check: item drops round a cleared area must not rise.</summary>
    internal static void WarnIfDropsRose(Vector3 centre, int dropsBefore, int dropsAfter)
    {
        if (dropsAfter > dropsBefore)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(System.FormattableString.Invariant(
                $"Road rocks: item drops near ({centre.x:F0},{centre.z:F0}) rose {dropsBefore} -> {dropsAfter} after clearing"));
    }

    /// <summary>Carve one rock (<see cref="RoadRockCarve.Carve"/>), or remove it whole when it has no chunks to carve; logs
    /// what changed. A carve refused because another peer owns the rock leaves it as it is (<c>refused</c>: its zone is
    /// looked at again), never removed whole; so is one with no chunks to carve that is a viaduct pier's
    /// (<paramref name="structure"/>) or reaches a zone explored before the network (<paramref name="farSideInOldLand"/>,
    /// RoadRockPolicy.OldLand.FarSide). Returns (carved, removed whole, refused).</summary>
    private static (int carved, int removed, bool refused) CarveOne(GameObject root, string line, RoadRules rules, bool inLocationArea = false,
        bool structure = false, bool farSideInOldLand = false)
    {
        long carving = DevBuild.Began;
        var r = RoadRockCarve.Carve(root, rules, inLocationArea);
        DevBuild.AddTime(ref RoadRockStats.CarveTicks, carving);
        if (r.outcome == RoadRockCarve.Outcome.Refused)
        {
            LogOnce($"Road rocks:{line}; carve: refused ({r.note}), kept");
            return (0, 0, true);
        }
        if (r.outcome != RoadRockCarve.Outcome.NotCarvable)
        {
            if (DevBuild.Built) line += System.FormattableString.Invariant(
                $"; carve: {r.outcome}, {r.onRoad} of {r.chunks} chunks in the road (mean {r.chunkSize:F1} m) + {r.unsupported} cut off{(r.inOldLand > 0 ? $", {r.inOldLand} left in a zone explored before the road network" : "")}{(r.swapped ? ", swapped for the fractured copy" : "")}{(r.note.Length > 0 ? " (" + r.note + ")" : "")}");
            // A rock the pass looked at and left alone is logged once: the
            // automatic pass revisits every loaded zone, and logging it
            // wrote the same line every cycle; never logging it left a
            // rock in the road with no trace of why.
            if (r.outcome != RoadRockCarve.Outcome.Untouched) Log("Road rocks:" + line);
            else LogOnce("Road rocks:" + line);
            if (r.outcome == RoadRockCarve.Outcome.Untouched) return (0, 0, false);
            DevBuild.Add(ref RoadRockStats.Carved);
            return (1, 0, false);
        }
        // A viaduct pier's rock, or one reaching explored land, is never removed whole (RoadRockPolicy.KeptWhenNotCarvable).
        if (RoadRockPolicy.KeptWhenNotCarvable(structure, farSideInOldLand) is string kept)
        {
            LogOnce($"Road rocks:{line}; carve: not carvable ({r.note}), kept: {kept}");
            return (0, 0, false);
        }
        if (DevBuild.Built) line += $"; carve: not carvable ({r.note}), removed whole";
        return (0, RemoveWhole(root, line), false);
    }

    /// <summary>Remove a rock whole, and the vegetation resting on it (<see cref="TakeWhatRestsOn"/>); logs it. Returns 1.</summary>
    private static int RemoveWhole(GameObject root, string line)
    {
        // What stands on it goes with it, read while its colliders still hold it up.
        TakeWhatRestsOn(root);
        if (RoadNetworkCommitLog.HasActiveCommits)
            RecordRemovedWholeRock(root);
        // ZNetScene.Destroy only schedules destruction: switch the colliders off now, so no
        // carve later in this pass sees a rock that is about to vanish holding the road.
        foreach (var c in root.GetComponentsInChildren<Collider>()) c.enabled = false;
        if (root.GetComponent<ZNetView>() != null) ZNetScene.instance.Destroy(root);
        else Object.Destroy(root);
        DevBuild.Add(ref RoadRockStats.Removed);
        Log("Road rocks:" + line + "; removed whole");
        return 1;
    }

    private static float WholeRockAttachSearchRadius(GameObject root)
    {
        float margin = RoadRockCarve.WidestRoadHalfWidth + RoadNetworkCommitLog.UndoRoadClearanceMargin;
        Collider[] parts = root.GetComponentsInChildren<Collider>();
        if (parts.Length == 0) return margin;
        Bounds b = parts[0].bounds;
        for (int i = 1; i < parts.Length; i++) b.Encapsulate(parts[i].bounds);
        Vector3 p = root.transform.position;
        float offset = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(b.center.x, b.center.z));
        return offset + new Vector2(b.extents.x, b.extents.z).magnitude + margin;
    }

    private static void RecordRemovedWholeRock(GameObject root)
    {
        ZNetView? view = root.GetComponent<ZNetView>();
        ZDO? zdo = view != null && view.IsValid() ? view.GetZDO() : null;
        if (zdo == null || PlayerChanges.IsPlayers(zdo) || zdo.GetInt(StructurePlans.MarkerHash) == 1) return;
        float radius = WholeRockAttachSearchRadius(root);
        RoadNetworkCommitLog.RecordCarvedRock(RockUndoKind.RemovedWhole, zdo.GetPrefab(),
            root.transform.position, root.transform.rotation, root.transform.localScale,
            zdo.m_uid, zdo.GetString(ZDOVars.s_health), searchRadius: radius);
    }

    private static HashSet<string>? s_vegetation;
    private static (ZoneSystem? zs, int count) s_vegetationKey;

    /// <summary>The world's own vegetation, by prefab name, built once per world.</summary>
    internal static HashSet<string> Vegetation()
    {
        var key = (ZoneSystem.instance, ZoneSystem.instance.m_vegetation.Count);
        if (s_vegetation != null && s_vegetationKey.zs == key.instance && s_vegetationKey.count == key.Count) return s_vegetation;
        var names = new HashSet<string>();
        foreach (var veg in ZoneSystem.instance.m_vegetation)
            if (veg.m_enable && veg.m_prefab != null) names.Add(veg.m_prefab.name);
        s_vegetationKey = (ZoneSystem.instance, ZoneSystem.instance.m_vegetation.Count);
        return s_vegetation = names;
    }

    private static int s_restMask;
    /// <summary>What vegetation can stand on: the candidates' layers and the terrain.</summary>
    private static int RestMask => s_restMask != 0 ? s_restMask : s_restMask = CandidateMask | LayerMask.GetMask("terrain");

    /// <summary>
    /// The world's vegetation resting on <paramref name="rock"/> (<see cref="RoadRockPolicy.RestsOn"/>: the first solid straight
    /// under it, from the top of its own body, is the rock's) removed with it, each logged; one the policy keeps
    /// (<see cref="RoadRockPolicy.KeptOffItsRock"/>) is logged and left. Looked for among the objects within the rock's body (its
    /// colliders' bounds), which anything standing on it reaches into. The one place a rock is removed whole, for the client's pass
    /// and the server's bake alike (<see cref="RunPass"/>), so both take the same vegetation. Returns how many went.
    /// </summary>
    private static int TakeWhatRestsOn(GameObject rock)
    {
        if (ZoneSystem.instance == null || ZNetScene.instance == null) return 0;
        Collider[] rockParts = rock.GetComponentsInChildren<Collider>();
        if (rockParts.Length == 0) return 0;
        Bounds body = rockParts[0].bounds;
        foreach (var part in rockParts) body.Encapsulate(part.bounds);
        var near = new HashSet<GameObject>();
        foreach (var collider in Physics.OverlapBox(body.center, body.extents, Quaternion.identity, CandidateMask, QueryTriggerInteraction.Ignore))
        {
            if (collider == null || collider.GetComponentInParent<Heightmap>() != null) continue;
            var view = collider.GetComponentInParent<ZNetView>();
            if (view == null || view.gameObject == rock || view.transform.IsChildOf(rock.transform)) continue;
            if (RoadRockCarve.GhostSpawned != null && !RoadRockCarve.GhostSpawned.Contains(view.gameObject)) continue;
            near.Add(view.gameObject);
        }
        HashSet<string> vegetation = Vegetation();
        int taken = 0;
        foreach (GameObject veg in near)
        {
            var view = veg.GetComponent<ZNetView>();
            if (view == null || !view.IsValid()) continue;
            Collider[] own = veg.GetComponentsInChildren<Collider>();
            Vector3 at = veg.transform.position;
            float top = at.y;
            foreach (var c in own) top = Mathf.Max(top, c.bounds.max.y);
            var down = Physics.RaycastAll(new Vector3(at.x, top, at.z), Vector3.down, top - body.min.y, RestMask, QueryTriggerInteraction.Ignore);
            System.Array.Sort(down, (a, b) => a.distance.CompareTo(b.distance));
            if (!RoadRockPolicy.RestsOn(down, h => System.Array.IndexOf(own, h.collider) >= 0, h => System.Array.IndexOf(rockParts, h.collider) >= 0))
            {
                if (DevBuild.RoadsLog && vegetation.Contains(RoadRockCarve.PrefabName(veg, view)))
                {
                    int first = System.Array.FindIndex(down, h => System.Array.IndexOf(own, h.collider) < 0);
                    string under = first < 0 ? "nothing" : System.FormattableString.Invariant(
                        $"{(down[first].collider.GetComponentInParent<Heightmap>() != null ? "the ground" : down[first].collider.transform.root.name)} at {down[first].point.y:F1}");
                    DevBuild.Say(System.FormattableString.Invariant(
                        $"Road rocks:  {RoadRockCarve.PrefabName(veg, view)} at ({at.x:F1},{at.y:F1},{at.z:F1}) over {RoadRockCarve.PrefabName(rock, rock.GetComponent<ZNetView>())}, not resting on it: first under it {under}"));
                }
                continue;
            }
            string name = RoadRockCarve.PrefabName(veg, view);
            Bounds vb = new Bounds(at, Vector3.zero);
            foreach (var c in own) vb.Encapsulate(c.bounds);
            string? kept = RoadRockPolicy.KeptOffItsRock(name, vegetation, veg.GetComponentInParent<Location>() != null,
                veg.GetComponentInParent<Piece>() != null, RoadRockPolicy.MayTouch(vb.min, vb.max), view.IsOwner());
            if (kept != null)
            {
                LogOnce(Resting(name, at, rock) + " -> keep: " + kept);
                continue;
            }
            if (RoadNetworkCommitLog.HasActiveCommits && view.GetZDO() is ZDO vegZdo && !PlayerChanges.IsPlayers(vegZdo))
                RoadNetworkCommitLog.RecordClearedVegetation(vegZdo.GetPrefab(), veg.transform.position,
                    veg.transform.rotation, veg.transform.localScale, wasTurnedLog: false,
                    previousRotation: veg.transform.rotation, originalZdoId: vegZdo.m_uid,
                    searchRadius: WholeRockAttachSearchRadius(rock));
            foreach (var c in own) c.enabled = false;
            ZNetScene.instance.Destroy(veg);
            DevBuild.Add(ref RoadRockStats.RemovedWithRocks);
            Log(Resting(name, at, rock) + " -> removed with it");
            taken++;
        }
        return taken;
    }

    private static string Resting(string name, Vector3 at, GameObject rock) => System.FormattableString.Invariant(
        $"Road rocks:  {name} at ({at.x:F1},{at.y:F1},{at.z:F1}) resting on {RoadRockCarve.PrefabName(rock, rock.GetComponent<ZNetView>())}");

    // Every rock changed goes to the log: the automatic clearing has no console.
    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    private static void Log(string line) => DevBuild.Say(line);
}
