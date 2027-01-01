using System.Collections.Generic;
using System.Linq;

namespace ProceduralRoads;

/// <summary>Known natural boulders and copper and silver deposits only, never tin, fragments or arbitrary destructibles.</summary>
public static class RoadRockPolicy
{
    /// <summary>How far past a rock's footprint a road's or a structure's walking box can reach it: the widest of the road (its
    /// width, <see cref="RoadConstants.RoadWidth"/>, 4 m, as the carve always reached) and the decks of another width, a
    /// viaduct's (<see cref="DvergrViaduct.HalfWidth"/>) and a Dvergr wood deck's (half its <see cref="DvergrWoodBridge.BeamLength"/>).
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).</summary>
    public static float CarveReach =>
        UnityEngine.Mathf.Max(RoadConstants.RoadWidth, UnityEngine.Mathf.Max(DvergrViaduct.HalfWidth, DvergrWoodBridge.BeamLength / 2f));

    /// <summary>Height of the clearance over a walking surface: a player's
    /// (<see cref="PlayerHeight"/>) with a little room over the head.</summary>
    public const float ClearanceHeight = 2f;

    /// <summary>A clearance starts this far above the walking surface (a road's ground, a staircase's walk), so a chunk whose
    /// top only reaches the surface stays.</summary>
    public const float ClearanceLift = 0.1f;

    /// <summary>The player's collision capsule, read from the Player prefab:
    /// 1.85 m tall, 0.49 m radius, standing on its feet.</summary>
    public const float PlayerHeight = 1.85f;
    public const float PlayerWidth = 0.98f;
    /// <summary>The narrowest way a carve leaves through a rock: the player's
    /// width and about a quarter metre either side, so walking it never catches
    /// (the smallest possible hole in the rock the player can
    /// reliably fit through).</summary>
    public const float MinOpening = 1.5f;

    /// <summary>
    /// The way a carve opens through a rock, as the strips of a clearance
    /// <paramref name="width"/> metres wide cut into <paramref name="strips"/>
    /// across the road: every strip reaching within half <see cref="MinOpening"/>
    /// of the road's centre line, so the way runs along the road where a player
    /// walks it, the same from one road point to the next. A clearance no wider
    /// than <see cref="MinOpening"/> is the way in full. The rest of the
    /// clearance keeps what stands in it.
    /// </summary>
    public static (int first, int last) WayStrips(int strips, float width)
    {
        if (strips <= 0) return (0, -1);
        if (width <= MinOpening) return (0, strips - 1);
        float strip = width / strips, half = width * 0.5f, way = MinOpening * 0.5f;
        int first = System.Math.Max(0, (int)System.Math.Floor((half - way) / strip + 1e-4f));
        int last = System.Math.Min(strips - 1, (int)System.Math.Ceiling((half + way) / strip - 1e-4f) - 1);
        return (first, last);
    }

    /// <summary>
    /// Whether whatever spans <paramref name="min"/> to <paramref name="max"/> (a zone's centre, a rock's chunk, a piece of
    /// vegetation: its colliders' bounds) may be taken at all: never where any of it is in a zone explored before the road
    /// network reached the world (NetworkCutoff.ExcludesAny), the players' landscape, which the network never edits. A whole
    /// rock is judged by <see cref="OldLandOf"/>.
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static bool MayTouch(UnityEngine.Vector3 min, UnityEngine.Vector3 max, HashSet<Vector2s>? opened = null) =>
        !NetworkCutoff.ExcludesAny(new UnityEngine.Vector2(min.x, min.z), new UnityEngine.Vector2(max.x, max.z), opened);

    /// <summary>How a rock stands to the land explored before the road network (<see cref="OldLandOf"/>).</summary>
    public enum OldLand
    {
        /// <summary>None of its body is in an explored zone: judged as any rock.</summary>
        None,
        /// <summary>Rooted in a zone generated with the network (a new rock no player has seen), its far side reaching an
        /// explored zone: its root zone's rock, carved as any (the chunks the road needs, which are never in an explored
        /// zone), but never removed whole, and no chunk of it in an explored zone is taken (<see cref="MayTouch"/> per chunk).</summary>
        FarSide,
        /// <summary>Rooted in an explored zone: the players' landscape, kept whole wherever its body reaches, a road next door too.</summary>
        Rooted,
    }

    /// <summary>
    /// How a rock rooted at <paramref name="root"/> whose body spans <paramref name="min"/> to <paramref name="max"/> (its
    /// colliders' bounds) stands to the land explored before the road network: judged by its root's zone and its body's.
    /// The one question every rock pass asks of a rock (the live pass, the server's ghost pass and its saved-rock pass all
    /// judge through RoadRockProbe). The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    /// <param name="opened">The zones a manual road not built yet would open (NetworkCutoff.ExcludesAny).</param>
    public static OldLand OldLandOf(UnityEngine.Vector3 root, UnityEngine.Vector3 min, UnityEngine.Vector3 max, HashSet<Vector2s>? opened = null) =>
        MayTouch(min, max, opened) ? OldLand.None : MayTouch(root, root, opened) ? OldLand.FarSide : OldLand.Rooted;

    /// <summary>The verdict on a rock rooted in an explored zone (<see cref="OldLand.Rooted"/>).</summary>
    public const string KeptRootedInOldLand = "keep: rooted in a zone explored before the road network";

    /// <summary>What a rock whose far side reaches an explored zone (<see cref="OldLand.FarSide"/>) adds to its line.</summary>
    public const string FarSideNote = "far side in a zone explored before the road network: carved by its root zone, nothing taken there";

    /// <summary>A zone is 64 m across: 46 m from its centre reaches its corners.</summary>
    public const float ZoneCornerReach = 46f;

    /// <summary>
    /// Whether the live pass looks at a zone at all: it has road, or a road point or ANY structure (a bridge or viaduct deck,
    /// wooden or Dvergr, a staircase, a spanned ford) lies within <paramref name="ownReach"/>, the reach of the zone's own
    /// clearable rocks (<see cref="OwnRockReach"/>, never under <see cref="ZoneCornerReach"/>), which its probe then
    /// covers (<see cref="RoadWithin"/>, the question the server's ghost pass asks too), so a roadless zone whose rock
    /// reaches over the road next door is looked at -- and the zone is not one NetworkCutoff leaves as the players found it.
    /// </summary>
    public static bool ZoneNeedsLook(Vector2s zone, UnityEngine.Vector3 zoneCentre, float ownReach) =>
        MayTouch(zoneCentre, zoneCentre) &&
        (RoadSpatialGrid.GetRoadPointsInZone(zone).Count > 0 || RoadWithin(zoneCentre, ownReach));

    /// <summary>Whether a road point or a structure (<see cref="StructurePlans.AnyStructureNear"/>) lies within
    /// <paramref name="reach"/> of a zone's centre: the one question every rock pass (the live pass, the ghost pass, the
    /// saved-rock pass) asks of a zone's own rocks' reach before it probes there.</summary>
    public static bool RoadWithin(UnityEngine.Vector3 centre, float reach) =>
        RoadSpatialGrid.GetRoadPointsNearPosition(centre, reach).Count > 0 || StructurePlans.AnyStructureNear(centre, reach);

    /// <summary>Whether a zone the live pass finished with at network <paramref name="older"/>, probed <paramref name="reach"/> round
    /// <paramref name="centre"/> (its own rocks' reach, <see cref="OwnRockReach"/>, whatever size they are), has nothing new to look at on
    /// the network as it is: that is the same network with appends, and none of them changed a zone the probe reads
    /// (RoadSpatialGrid.ZonesChangedSince; <see cref="Reads"/>). Never for a zone finished without its rocks read (an infinite reach).</summary>
    public static bool StillFinished(UnityEngine.Vector3 centre, float reach, int older) =>
        !float.IsInfinity(reach) && RoadSpatialGrid.ZonesChangedSince(older) is { } changed && !Reads(centre, reach, changed.Contains);

    /// <summary>Whether a probe <paramref name="reach"/> round <paramref name="centre"/> reads any zone <paramref name="any"/> says: those
    /// its road points stand in, as far out as their headings are read from (RockClearances.HeadingReach), and its structures' boxes.</summary>
    public static bool Reads(UnityEngine.Vector3 centre, float reach, System.Func<Vector2s, bool> any)
    {
        if (float.IsInfinity(reach)) return true;
        var (x0, x1, y0, y1) = RoadConstants.ZonesWithin(new UnityEngine.Vector2(centre.x, centre.z), reach + RockClearances.HeadingReach);
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                if (any(new Vector2s(x, y))) return true;
        return false;
    }

    /// <summary>Squared distance on the ground plane (the live rock pass orders its zones by their distance from the player).</summary>
    public static float FlatDistanceSquared(float dx, float dz) => dx * dx + dz * dz;

    /// <summary>The order of the live rock pass: of the zones that still need a look, the nearest the player first, then the next
    /// nearest, as long as each probe leaves no carves to run. Candidates are taken in order of their
    /// <paramref name="distancesSquared"/> (ties by list order); each is asked <paramref name="ready"/> at most once, in that order
    /// (it is where a zone not needing a look is marked done), and a ready one is probed. A probe that returns true left carves
    /// pending (they run over the following frames) and ends the chain; one that returns false (nothing to carve) lets the next
    /// ready zone be probed in the same tick, while the tick is inside <paramref name="budgetMs"/> (<see cref="CarvesMoreThisFrame"/>:
    /// at least one probe). <paramref name="order"/> is scratch. Returns how many zones were probed.</summary>
    public static int ProbeNearestFirst(IReadOnlyList<float> distancesSquared, List<int> order, System.Func<int, bool> ready,
        System.Func<int, bool> probe, System.Func<double> elapsedMs, double budgetMs)
    {
        order.Clear();
        for (int i = 0; i < distancesSquared.Count; i++) order.Add(i);
        order.Sort((a, b) =>
        {
            int c = distancesSquared[a].CompareTo(distancesSquared[b]);
            return c != 0 ? c : a.CompareTo(b);
        });
        int probed = 0;
        foreach (int i in order)
        {
            if (probed > 0 && !CarvesMoreThisFrame(probed, elapsedMs(), budgetMs)) break;
            if (!ready(i)) continue;
            probed++;
            if (probe(i)) break;
        }
        return probed;
    }

    /// <summary>Where the players are, flat: each connected peer twice, where its character is now (<see cref="PeerPosition"/>:
    /// the freshest the server has) and its reference position (what the game generates and keeps zones round for it, sent
    /// every few seconds, so it lags), and the host's own player, which the peer list leaves out. Empty when nobody is. What
    /// the bake orders its zones by and the staged queue its islands (StagedIslands.Tick, the zones about to be generated round each).</summary>
    internal static List<(float x, float z)> PlayerReferences()
    {
        var references = new List<(float x, float z)>();
        if (ZNet.instance != null)
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                UnityEngine.Vector3 now = PeerPosition(peer);
                references.Add((now.x, now.z));
                if (now != peer.m_refPos) references.Add((peer.m_refPos.x, peer.m_refPos.z));
            }
        if (Player.m_localPlayer != null)
            references.Add((Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z));
        return references;
    }

    /// <summary>Where <paramref name="peer"/> stands now: its character's position as its client last synced it (ZDO), else its
    /// reference position (no character yet), as the bake's peer probe reads it.</summary>
    internal static UnityEngine.Vector3 PeerPosition(ZNetPeer peer)
    {
        ZDO? character = peer.m_characterID.IsNone() || ZDOMan.instance == null ? null : ZDOMan.instance.GetZDO(peer.m_characterID);
        return character != null ? character.GetPosition() : peer.m_refPos;
    }

    /// <summary>Squared ground distance from (<paramref name="x"/>, <paramref name="z"/>) to the nearest of the
    /// <paramref name="references"/> (the connected players' reference positions); to the world centre when there are none.</summary>
    public static float NearestReferenceDistanceSquared(IReadOnlyList<(float x, float z)> references, float x, float z)
    {
        if (references.Count == 0) return FlatDistanceSquared(x, z);
        float best = float.PositiveInfinity;
        for (int i = 0; i < references.Count; i++)
            best = System.Math.Min(best, FlatDistanceSquared(x - references[i].x, z - references[i].z));
        return best;
    }

    /// <summary><see cref="NearestReferenceDistanceSquared(IReadOnlyList{ValueTuple{float, float}}, float, float)"/> from the nearest point of
    /// the box <paramref name="min"/>..<paramref name="max"/>: no more than from any point in it.</summary>
    public static float NearestReferenceDistanceSquared(IReadOnlyList<(float x, float z)> references, UnityEngine.Vector2 min, UnityEngine.Vector2 max)
    {
        float From(float x, float z) => FlatDistanceSquared(System.Math.Max(0f, System.Math.Max(min.x - x, x - max.x)), System.Math.Max(0f, System.Math.Max(min.y - z, z - max.y)));
        if (references.Count == 0) return From(0f, 0f);
        float best = float.PositiveInfinity;
        for (int i = 0; i < references.Count; i++) best = System.Math.Min(best, From(references[i].x, references[i].z));
        return best;
    }

    /// <summary>The server bake's zone queue order: <paramref name="zones"/> sorted nearest first by
    /// <paramref name="distanceSquared"/> (the zone's distance to the nearest player, or to the world centre with none);
    /// ties keep their list order.</summary>
    public static void SortNearestFirst<T>(List<T> zones, System.Func<T, float> distanceSquared)
    {
        var keyed = new List<(float d, int i, T zone)>(zones.Count);
        for (int i = 0; i < zones.Count; i++) keyed.Add((distanceSquared(zones[i]), i, zones[i]));
        keyed.Sort((a, b) => { int c = a.d.CompareTo(b.d); return c != 0 ? c : a.i.CompareTo(b.i); });
        for (int i = 0; i < keyed.Count; i++) zones[i] = keyed[i].zone;
    }

    /// <summary>How many narrow capsules across the road a count of what blocks it uses (the viaduct parapet's overlap rule).</summary>
    public const int Slots = 5;

    /// <summary>Slot <paramref name="k"/> of <paramref name="slots"/> narrow capsules across a road <paramref name="width"/>
    /// wide, which a count of what blocks uses: its centre's offset across the road from the centre line,
    /// and its radius (the road's width shared out between them).</summary>
    public static (float offset, float radius) Slot(int k, int slots, float width)
    {
        float half = width * 0.5f;
        return ((-1f + (2f * k + 1f) / slots) * half, half / slots);
    }
    /// <summary>A rock smaller than this (bounds diagonal, m) is never carved: one in the road's
    /// clearance is removed whole: a small rock is kept or cleared, never cut (keeping it was
    /// measured to leave the centre of the lane blocked at four of 28 sites).</summary>
    public const float CarveMinSize = 12f;

    // Shared rocks also occur outside these biomes. The instance biome and
    // enabled vegetation registration are checked separately before removal.
    // Copper (Black Forest) and silver (Mountain; rock3_silver is the older silver deposit, off in the world's
    // vegetation) deposits are carved like boulders, with no ore left behind: each is a Destructible that swaps
    // for a networked fractured MineRock5 on its first hit, the thing the carve works on. Tin (MineRock_Tin) has
    // no fractured version and the legacy MineRock_Copper no MineRock5, so they stay.
    private static readonly HashSet<string> NaturalBoulders = new() { "rock1_mountain", "rock2_mountain", "rock3_mountain",
        "rock3_mountain_1", "rock2_heath", "rock4_heath", "rock4_forest", "rock4_coast", "HeathRockPillar", "Rock_3", "Rock_4",
        "Rock_4_plains", "rock4_copper", "silvervein", "rock3_silver" };
    private static readonly HashSet<string> MistlandsBoulders = new() { "rock_mistlands1", "rock_mistlands2" };
    private static readonly HashSet<string> MistlandsCliffs = new() { "cliff_mistlands1", "cliff_mistlands2" };

    public static bool IsNaturalBoulder(string name) => NaturalBoulders.Contains(name);

    /// <summary>Whether carving removes a clearable rock in the road whole rather than cutting it: a small rock is
    /// (<see cref="CarveMinSize"/>, measured over the whole surviving rock: RoadRockCarve.SurvivingSize). A copper or
    /// silver deposit follows the same rule: no ore is kept back or dropped for it.</summary>
    public static bool CarveRemovesWhole(float size) => size < CarveMinSize;

    /// <summary>Whether a frame applying the carves a pass left for later carves one more: the first always (a carve
    /// cannot be split, and the queue must move), more only while the frame is inside <paramref name="budgetMs"/>.</summary>
    public static bool CarvesMoreThisFrame(int carvedThisFrame, double elapsedMs, double budgetMs) =>
        carvedThisFrame == 0 || elapsedMs < budgetMs;

    /// <summary>
    /// Whether an object round a zone keeps the zone from being finished: it will move on the game's next check
    /// (StaticPhysics: falls to its fall height or is pushed up to the ground) and the game simulates it now. The game
    /// moves such an object only inside the active area round the player (StaticPhysics.SUpdate skips it when
    /// ZNetScene.OutsideActiveArea), so one outside it never moves while the player stays where they are, and waiting
    /// for it on a timer never ends.
    /// </summary>
    public static bool HoldsZone(bool movesOnNextCheck, bool simulatedNow) => movesOnNextCheck && simulatedNow;

    /// <summary>What the automatic pass does with a zone it has just looked at.</summary>
    public enum ZoneVerdict
    {
        /// <summary>Nothing left: the zone is finished until it reloads or the network changes.</summary>
        Done,
        /// <summary>Looked at again on the retry timer: something the game or ownership settles over time.</summary>
        RetryOnTimer,
        /// <summary>Only objects the game does not simulate now are still to move: looked at again only when the
        /// player's zone changes (the active area moves with it), the zone reloads or the network changes.</summary>
        WaitForPlayerZone,
    }

    /// <summary>
    /// The verdict on a zone after its pass: <paramref name="holding"/> objects round it the game will still move
    /// (<see cref="HoldsZone"/>), <paramref name="unsimulated"/> that would move but sit outside the game's active area,
    /// <paramref name="unowned"/> rocks kept because nobody owns them there (<see cref="OwnedOnlyOnceNearer"/>: the game gives a ZDO an owner only inside the
    /// active area round a player, ZDOMan.ReleaseNearbyZDOS). Road points without ground or a rock another peer owns are
    /// retried on the timer, as are simulated movers; a zone with only unsimulated movers or unowned rocks waits for the
    /// player's zone to change rather than being marked done (nothing changes for either until the active area moves), so a
    /// rock that falls into the road, or that this peer comes to own, once the player comes close is still found.
    /// </summary>
    public static ZoneVerdict JudgeZone(int groundMisses, bool ownedElsewhere, int holding, int unsimulated, int unowned = 0)
    {
        if (groundMisses > 0 || ownedElsewhere || holding > 0) return ZoneVerdict.RetryOnTimer;
        return unsimulated > 0 || unowned > 0 ? ZoneVerdict.WaitForPlayerZone : ZoneVerdict.Done;
    }

    /// <summary>Whether a ZDO owner id is nobody's (owner 0), not another peer's.</summary>
    public static bool Unowned(long owner) => owner == 0L;

    /// <summary>Whether a rock left to its <paramref name="owner"/> waits for the player's zone to change (<see cref="JudgeZone"/>'s <c>unowned</c>): nobody's, outside the
    /// active area round the player. Inside that (<paramref name="active"/>) the game gives it an owner within seconds, and it is looked at again on the timer.</summary>
    public static bool OwnedOnlyOnceNearer(long owner, bool active) => Unowned(owner) && !active;

    /// <summary>Whether the zones waiting for the player's zone are looked at again: the player's zone
    /// (ZNet's reference position, the one the game simulates round) or the road network changed since they waited.</summary>
    public static bool ReleasesWaiting(Vector2s waitedFrom, int waitedVersion, Vector2s playerZoneNow, int versionNow) =>
        waitedFrom.x != playerZoneNow.x || waitedFrom.y != playerZoneNow.y || waitedVersion != versionNow;

    /// <summary>What the pass does with a rock it judged.</summary>
    public enum Taking { Keep, Carve, RemoveWhole }

    /// <summary>
    /// Whether a piece of the world's vegetation rests on a rock: the first solid under it, read straight down at its own position
    /// from the top of its own body (<paramref name="downward"/>, nearest first) past its own colliders (<paramref name="own"/>), is
    /// that rock's (<paramref name="ofTheRock"/>), not the terrain nor another object. The game stands vegetation on the first solid
    /// under its position as it places it (snapped to the static solid there), so this is the rock it was stood on; one standing on
    /// the ground beside a rock, or under a rock's overhang, meets the ground first. No distance, no margin: what lies under it
    /// decides. A rock removed whole takes what rests on it (RoadRockProbe), so nothing is left standing in the air.
    /// </summary>
    public static bool RestsOn<T>(IEnumerable<T> downward, System.Func<T, bool> own, System.Func<T, bool> ofTheRock)
    {
        foreach (T hit in downward)
        {
            if (own(hit)) continue;
            return ofTheRock(hit);
        }
        return false;
    }

    /// <summary>
    /// Why a piece of vegetation resting on a rock removed whole (<see cref="RestsOn"/>) stays, or null where it goes with the rock:
    /// only the world's own vegetation (<paramref name="vegetation"/>, the zone system's list) that is no rock itself (a rock is the
    /// rock clearing's, <see cref="IsClearableRock(string)"/>), never a location's part (<paramref name="locationChild"/>) nor a
    /// player's piece (<paramref name="piece"/>), never in a zone the network leaves as it is (<paramref name="mayTouch"/>,
    /// <see cref="MayTouch"/>), and only by its owner (<paramref name="owner"/>), as the rock under it is.
    /// </summary>
    public static string? KeptOffItsRock(string name, ICollection<string> vegetation, bool locationChild, bool piece, bool mayTouch, bool owner) =>
        !vegetation.Contains(name) ? "not the world's vegetation"
        : IsClearableRock(name) ? "a rock"
        : locationChild ? "a location's part"
        : piece ? "a piece"
        : !mayTouch ? "zone explored before the road network"
        : !owner ? "not owner"
        : null;

    /// <summary>
    /// How the pass (RoadRockProbe) takes a rock it judged. One a deck's clearance met (<paramref name="onDeck"/>,
    /// <see cref="RockClearance.WholeOnly"/>) and the deck takes (<see cref="DeckTakes"/>) goes whole: a rock through a deck
    /// is never carved, nor kept for its biome. Otherwise a rock the road's clearing takes (<paramref name="clears"/>) is
    /// carved, or removed whole when small (<see cref="CarveRemovesWhole"/>) or with no network view to carve; anything
    /// else is kept. A deposit is a rock like any other here. A Location's stakes the clearing takes (<paramref name="stakes"/>,
    /// LocationRock.ClearedForAWay) go whole: they are no rock to carve. A viaduct pier's rock the clearing takes
    /// (<paramref name="structure"/>, RoadRockHit.Structure) is only ever carved, whatever its size, and
    /// kept where it cannot be: its pier stands on it.
    /// A rock whose far side reaches an explored zone (<paramref name="farSideInOldLand"/>, <see cref="OldLand.FarSide"/>) is
    /// never removed whole, a deck's either: what the road or deck takes of it is carved where it has a network view, else it
    /// is kept, as are a Location's stakes reaching there.
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static Taking HowTaken(bool clears, bool deckTakes, bool onDeck, float size, bool networked, bool stakes = false, bool structure = false,
        bool farSideInOldLand = false)
    {
        if (farSideInOldLand)
            return (clears || (onDeck && deckTakes)) && !stakes && networked ? Taking.Carve : Taking.Keep;
        if (onDeck && deckTakes) return Taking.RemoveWhole;
        if (!clears) return Taking.Keep;
        if (structure) return networked ? Taking.Carve : Taking.Keep;
        if (stakes) return Taking.RemoveWhole;
        return networked && !CarveRemovesWhole(size) ? Taking.Carve : Taking.RemoveWhole;
    }

    /// <summary>
    /// Whether a rock the pass takes (<paramref name="taking"/>, <see cref="HowTaken"/>) is not this peer's to take now: a networked one it
    /// does not own (<paramref name="owner"/>), another peer's or nobody's (<see cref="Unowned"/>). It is left as it is, and its zone
    /// looked at again (<see cref="JudgeZone"/>). Asked by the act of clearing alone: a road clears the rock whoever owns it.
    /// </summary>
    public static bool LeftToItsOwner(Taking taking, bool networked, bool owner) => taking != Taking.Keep && networked && !owner;

    /// <summary>
    /// Whether a deck's clearance (a bridge's or a viaduct's, <see cref="RockClearance.WholeOnly"/>) takes a rock it meets:
    /// any rock the clearing knows (a boulder, a copper or silver deposit, a Mistlands rock or cliff, with <paramref name="mist"/> and
    /// <paramref name="cliffs"/>), in any biome, whether or not the world's vegetation lists it -- unless a location holds it (a
    /// part of a location, or a location's own rock on its approach: <paramref name="protectedLocation"/>), a player built it, or
    /// it is not loaded (<see cref="CanClear"/>'s same holds). The biome rule kept a coastal rock in the Mistlands
    /// standing through a bridge's deck.
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static bool DeckTakes(string name, bool mist, bool cliffs,
        bool protectedLocation, bool playerPiece, bool hasNetworkView, bool validView) =>
        (IsNaturalBoulder(name) || IsMistlandsRock(name, mist, cliffs)) && Free(protectedLocation, playerPiece, hasNetworkView, validView);

    /// <summary>No location holds the rock, no player built it, and it is there to be changed (no network view, or a valid
    /// one): what every clearing asks before taking a rock.</summary>
    private static bool Free(bool protectedLocation, bool playerPiece, bool hasNetworkView, bool validView) =>
        !protectedLocation && !playerPiece && (!hasNetworkView || validView);

    /// <summary>Every rock prefab clearing may touch, the lists above written once.</summary>
    public static readonly string[] KnownRocks = NaturalBoulders.Concat(MistlandsBoulders).Concat(MistlandsCliffs).ToArray();

    /// <summary>
    /// The names the clearing rules are asked about for an object. A rock
    /// that has been carved (or mined) is its fractured copy, "rock1_mountain_frac",
    /// and is judged as the rocks that fracture into it: one fractured prefab
    /// can serve several (rock_mistlands2 and rock4_forest share
    /// rock4_forest_frac). Anything else is judged by its own name.
    /// </summary>
    public static IReadOnlyList<string> PolicyNames(string name, IReadOnlyDictionary<string, List<string>> fracturedFrom) =>
        fracturedFrom.TryGetValue(name, out var sources) && sources.Count > 0 ? sources : new[] { name };

    /// <summary>Whether a rock is one of the network's own structure pieces, a viaduct pier's rock: its ZDO
    /// carries the structure's marker (<paramref name="marked"/>, StructurePlans.MarkerHash), no player's Piece is on it, and
    /// its prefab, or the one it is the fractured copy of (<paramref name="policyNames"/>, <see cref="PolicyNames"/>: a pier
    /// rock carved once keeps its marker, RoadRockCarve.Carve), is the pier rock (StructurePiece.Scaled). Read by the rock
    /// pass (RoadRockProbe), the live pass and the bake alike.</summary>
    public static bool IsStructureRock(IReadOnlyList<string> policyNames, bool piece, bool marked)
    {
        if (!marked || piece) return false;
        foreach (string n in policyNames) if (StructurePiece.Scaled(n)) return true;
        return false;
    }

    /// <summary>
    /// Which chunks to take at one road point so the road stays passable: the
    /// clearance is cut into strips across the road, and every chunk in a strip
    /// of the way (<see cref="WayStrips"/>) goes, nearest the centre line first.
    /// A chunk only in the strips beside the way stays, so a rock keeps its
    /// edges in the road but never the line a player walks. What else stands in
    /// the way (a tree, a rock that is not ours) is judged on its own and
    /// changes nothing here: the way was once any open run of strips, so a rock
    /// standing on the centre line was kept whenever the road beside it was
    /// open, and the opening wandered from side to side along the road.
    /// </summary>
    /// <param name="blockers">per strip, the removable chunks in it (only the way's strips are read)</param>
    /// <param name="width">the clearance's width, m</param>
    /// <param name="removed">chunks already taken; the ones chosen here are added</param>
    /// <returns>the chunks chosen here, in the order taken</returns>
    public static List<int> ChunksInTheWay(IReadOnlyList<IReadOnlyCollection<int>> blockers, float width, ISet<int> removed)
    {
        var taken = new List<int>();
        var (first, last) = WayStrips(blockers.Count, width);
        var order = new List<int>();
        for (int s = first; s <= last; s++) order.Add(s);
        float mid = (blockers.Count - 1) * 0.5f;
        order.Sort((a, b) => System.Math.Abs(a - mid) != System.Math.Abs(b - mid) ? System.Math.Abs(a - mid).CompareTo(System.Math.Abs(b - mid)) : a.CompareTo(b));
        foreach (int s in order)
            foreach (int c in blockers[s])
                if (removed.Add(c)) taken.Add(c);
        return taken;
    }

    /// <summary>
    /// Whether a carve that swapped a whole rock for its fractured copy puts the
    /// whole rock back: only when no chunk of the copy is taken and the whole
    /// rock does not itself stand in the way. The whole rock's collider is not
    /// the shape of its chunks; where it reaches into the way and no chunk does,
    /// putting it back leaves the road blocked by a rock nobody can see there
    /// (rock4_copper, measured: two deposits stood up to 2 m over a road's
    /// centre line), and the copy with every chunk kept clears it.
    /// </summary>
    public static bool RestoresWholeRock(int chunksTaken, bool wholeRockInTheWay) => chunksTaken == 0 && !wholeRockInTheWay;

    /// <summary>How far apart two fragments of one rock may be and still touch, m: how far a corner of one may be from
    /// a corner of the other (<see cref="TouchingFragments"/>).</summary>
    public const float FragmentTouch = 0.1f;

    /// <summary>
    /// Which fragments of one rock touch, from their real shapes: two touch when a corner of one (a vertex of its
    /// mesh, in world space) lies within <see cref="FragmentTouch"/> of a corner of the other. A fractured rock is cut
    /// into cells that share their faces, so fragments that meet share those faces' corners, and fragments a gap apart
    /// share none. Bounds do not tell: a slanted fragment's box reaches far past its shape, and fragments up to metres
    /// apart, across the fragment a carve took between them, were counted as touching (measured on a fractured
    /// Mistlands cliff: 79 of 547 pairs whose boxes met were 0.3 to 3 m apart), which held a carve's cut-off fragments
    /// up in the air. Measured on fractured cliffs and boulders, shared corners find all but a handful of the pairs
    /// whose shapes come within <see cref="FragmentTouch"/>, those few within a centimetre or two of it.
    /// </summary>
    /// <param name="corners">per fragment, its corners in world space</param>
    /// <returns>per fragment, the fragments touching it (symmetric); a fragment touching none has no entry</returns>
    public static Dictionary<int, HashSet<int>> TouchingFragments(IReadOnlyDictionary<int, UnityEngine.Vector3[]> corners)
    {
        float cell = FragmentTouch, reach = FragmentTouch * FragmentTouch;
        var grid = new Dictionary<(int, int, int), List<(int fragment, UnityEngine.Vector3 at)>>();
        (int, int, int) Cell(UnityEngine.Vector3 v) =>
            ((int)System.Math.Floor(v.x / cell), (int)System.Math.Floor(v.y / cell), (int)System.Math.Floor(v.z / cell));
        foreach (var kv in corners)
            foreach (var v in kv.Value)
            {
                var key = Cell(v);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<(int, UnityEngine.Vector3)>();
                list.Add((kv.Key, v));
            }
        var touching = new Dictionary<int, HashSet<int>>();
        foreach (var kv in grid)
        {
            var (cx, cy, cz) = kv.Key;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var near)) continue;
                        foreach (var (a, va) in kv.Value)
                            foreach (var (b, vb) in near)
                            {
                                float ex = va.x - vb.x, ey = va.y - vb.y, ez = va.z - vb.z;
                                if (a == b || ex * ex + ey * ey + ez * ez > reach) continue;
                                if (!touching.TryGetValue(a, out var ta)) touching[a] = ta = new HashSet<int>();
                                if (!touching.TryGetValue(b, out var tb)) touching[b] = tb = new HashSet<int>();
                                ta.Add(b); tb.Add(a);
                            }
                    }
        }
        return touching;
    }
    /// <summary>How far over the ground a fragment's lowest point may be and still stand on it, m.</summary>
    public const float GroundTouch = 0.3f;

    /// <summary>Whether a fragment whose underside is at <paramref name="underside"/> stands on ground at
    /// <paramref name="ground"/>: within <see cref="GroundTouch"/> over it, or reaching under it.</summary>
    public static bool StandsOn(float underside, float ground) => underside <= ground + GroundTouch;

    /// <summary>
    /// The ground a column under a fragment is judged on, as the players will have it: the loaded terrain where its zone's
    /// terrain is ready (<paramref name="zoneReady"/>: its heightmap built and its road terrain written) and answers there;
    /// anywhere else <paramref name="finished"/>, the finished ground the terrain writer leaves (StructureGround.At). A rock
    /// is carved once its own zone is ready, and a large one reaches over the zones round it: a zone not loaded yet has no
    /// ground to read, and one just loaded may not have its road cut yet. Read so, a fragment over such a zone stood on
    /// nothing anyone had read and held up every fragment touching it, and the carve left them hanging (a mountain boulder
    /// and a Mistlands cliff, each on a zone corner, their next zone loaded after the carve: "+ 0 cut off").
    /// False when neither answers (no world generator, or NaN).
    /// </summary>
    public static bool FragmentGround(bool zoneReady, bool terrainRead, float terrain, float finished, out float ground)
    {
        if (zoneReady && terrainRead) { ground = terrain; return true; }
        ground = finished;
        return !float.IsNaN(finished);
    }

    /// <summary>What a carve takes of a rock (<see cref="TakeChunks"/>).</summary>
    public readonly struct ChunkTaking
    {
        /// <summary>The chunks taken: the first <see cref="InTheRoad"/> in the road, then those that cuts off.</summary>
        public readonly List<int> Taken;
        public readonly int InTheRoad;
        /// <summary>Chunks in the road left standing: in a zone explored before the network.</summary>
        public readonly int LeftInOldLand;
        /// <summary>Nothing taken: a chunk the carve would cut off is in such a zone (<see cref="RefusedOverOldLand"/>).</summary>
        public readonly bool Refused;
        public ChunkTaking(List<int> taken, int inTheRoad, int leftInOldLand, bool refused)
        { Taken = taken; InTheRoad = inTheRoad; LeftInOldLand = leftInOldLand; Refused = refused; }
    }

    /// <summary>Why a carve took nothing of a rock (<see cref="ChunkTaking.Refused"/>).</summary>
    public const string RefusedOverOldLand =
        "kept whole: the carve would leave a chunk in a zone explored before the road network with nothing to hold it";

    /// <summary>
    /// The chunks a carve takes of the <paramref name="chosen"/> ones in the road (RoadRockCarve.ChooseChunks): none in a zone
    /// explored before the road network (<paramref name="inOldLand"/>, <see cref="MayTouch"/> of its body), the players'
    /// landscape; then what taking the rest cuts off (<paramref name="cutOffBy"/>, <see cref="CutOff"/>). Where any chunk so
    /// cut off is in such a zone, nothing is taken (reject, never protect: no chunk is left hanging over the explored land, and
    /// the rock stays whole as the world placed it). Only a rock whose far side reaches such a zone (<see cref="OldLand.FarSide"/>)
    /// has chunks there. The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static ChunkTaking TakeChunks(IEnumerable<int> chosen, System.Func<int, bool> inOldLand, System.Func<ICollection<int>, IEnumerable<int>> cutOffBy)
    {
        var taken = new List<int>();
        int left = 0;
        foreach (int i in chosen)
        {
            if (taken.Contains(i)) continue;
            if (inOldLand(i)) left++;
            else taken.Add(i);
        }
        int inTheRoad = taken.Count;
        if (inTheRoad == 0) return new ChunkTaking(taken, 0, left, false);
        var cut = new List<int>();
        foreach (int i in cutOffBy(taken))
        {
            if (inOldLand(i)) return new ChunkTaking(new List<int>(), 0, left, true);
            if (!taken.Contains(i) && !cut.Contains(i)) cut.Add(i);
        }
        taken.AddRange(cut);
        return new ChunkTaking(taken, inTheRoad, left, false);
    }

    /// <summary>Why a rock judged for carving that has no chunks to carve (not a MineRock5, no fractured copy) is kept rather
    /// than removed whole, or null where it goes whole: a viaduct pier's rock (<paramref name="structure"/>) stays, its pier
    /// stands on it; one whose far side reaches a zone explored before the network (<paramref name="farSideInOldLand"/>,
    /// <see cref="OldLand.FarSide"/>) stays, removed whole it would take its far side out of that zone.</summary>
    public static string? KeptWhenNotCarvable(bool structure, bool farSideInOldLand) =>
        structure ? "a viaduct pier's rock"
        : farSideInOldLand ? "it reaches a zone explored before the road network"
        : null;

    /// <summary>
    /// The fragments a carve leaves with nothing to hold them: a fragment stays
    /// while it touches the ground, or touches -- from below, the side or above --
    /// another remaining fragment of the same rock that stays, so it goes only
    /// once no chain of touching fragments joins it to one on the ground.
    /// Removing one can cut off others; all of them are returned at once.
    /// Neighbouring rocks, trees and pieces hold nothing up: they are not part
    /// of the rock and may be cleared on their own. A fragment the world placed
    /// with no such chain (a rock perched on another) was not cut off by the
    /// carve and stays as it was.
    /// </summary>
    /// <param name="standing">the rock's fragments standing before the carve</param>
    /// <param name="taken">the fragments the carve takes</param>
    /// <param name="onGround">whether a fragment's lowest point is on the ground (<see cref="GroundTouch"/>)</param>
    /// <param name="touch">whether two fragments touch (<see cref="TouchingFragments"/>); symmetric</param>
    public static List<int> CutOff(IReadOnlyCollection<int> standing, ICollection<int> taken,
        System.Func<int, bool> onGround, System.Func<int, int, bool> touch)
    {
        var before = Held(standing, onGround, touch);
        var left = standing.Where(i => !taken.Contains(i)).ToList();
        var after = Held(left, onGround, touch);
        return left.Where(i => before.Contains(i) && !after.Contains(i)).ToList();
    }

    /// <summary>The fragments joined to the ground, fragment to touching fragment.</summary>
    private static HashSet<int> Held(IReadOnlyCollection<int> fragments, System.Func<int, bool> onGround, System.Func<int, int, bool> touch)
    {
        var held = new HashSet<int>(fragments.Where(onGround));
        var queue = new Queue<int>(held);
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            foreach (int j in fragments)
                if (!held.Contains(j) && touch(i, j)) { held.Add(j); queue.Enqueue(j); }
        }
        return held;
    }

    /// <summary>The road's direction at a point: toward the nearest other
    /// stored point, ignoring duplicates (a point is stored once per grid cell
    /// it touches) and anything beyond 3 m.</summary>
    public static UnityEngine.Vector2 Heading(RoadSpatialGrid.RoadPoint point, List<RoadSpatialGrid.RoadPoint> all)
    {
        var dir = new UnityEngine.Vector2(1f, 0f); float best = float.MaxValue;
        foreach (var q in all)
        {
            float d = (q.p - point.p).sqrMagnitude;
            if (d > 0.04f && d < best && d < 9f) { best = d; dir = (q.p - point.p).normalized; }
        }
        return dir;
    }

    /// <summary>
    /// How far round a zone's centre a pass over that zone's own objects must
    /// look for road points: <paramref name="zoneReach"/> (its corners), or
    /// further when one of its rocks reaches out of it. A clearance can meet a
    /// rock only at a road point within <paramref name="roadReach"/> of the
    /// rock's horizontal bounds, and the farthest point of the bounds from the
    /// centre is a corner. Bounds are (min, max) in x and z.
    /// </summary>
    public static float OwnObjectsReach(UnityEngine.Vector2 centre,
        IEnumerable<(UnityEngine.Vector2 min, UnityEngine.Vector2 max)> bounds, float zoneReach, float roadReach)
    {
        float reach = zoneReach;
        foreach (var (min, max) in bounds)
        {
            float dx = System.Math.Max(System.Math.Abs(min.x - centre.x), System.Math.Abs(max.x - centre.x));
            float dz = System.Math.Max(System.Math.Abs(min.y - centre.y), System.Math.Abs(max.y - centre.y));
            reach = System.Math.Max(reach, (float)System.Math.Sqrt(dx * dx + dz * dz) + roadReach);
        }
        return reach;
    }

    /// <summary>How far round a zone's centre its own clearable rocks (<paramref name="objects"/>: the zone's objects, of which
    /// only clearable rocks count, <see cref="IsClearableRock(string, IReadOnlyDictionary{string, List{string}})"/>) reach,
    /// a road's or deck's reach included (<see cref="CarveReach"/>); never under <see cref="ZoneCornerReach"/>. The one rule
    /// for the three rock passes: the live pass (RoadRockClearing, over the loaded zone's live rocks), the ghost pass
    /// (over the objects generation just placed) and the saved-rock pass (over those it brought alive), each asking
    /// <see cref="RoadWithin"/> of it and probing that far.</summary>
    public static float OwnRockReach(UnityEngine.Vector3 centre, IEnumerable<UnityEngine.GameObject> objects,
        IReadOnlyDictionary<string, List<string>> fracturedFrom)
    {
        var bounds = new List<(UnityEngine.Vector2 min, UnityEngine.Vector2 max)>();
        foreach (var go in objects)
        {
            if (go == null || !IsClearableRock(RoadRockCarve.PrefabName(go, go.GetComponent<ZNetView>()), fracturedFrom)) continue;
            foreach (var c in go.GetComponentsInChildren<UnityEngine.Collider>())
                bounds.Add((new UnityEngine.Vector2(c.bounds.min.x, c.bounds.min.z), new UnityEngine.Vector2(c.bounds.max.x, c.bounds.max.z)));
        }
        return OwnObjectsReach(new UnityEngine.Vector2(centre.x, centre.z), bounds, ZoneCornerReach, CarveReach);
    }

    /// <summary>Whether any clearing rule could take this prefab (every rock in <see cref="KnownRocks"/>). The one owner of which rocks a road clears or carves (docs/OWNERS.md).</summary>
    public static bool IsClearableRock(string name) => IsNaturalBoulder(name) || IsMistlandsRock(name, true, true);

    /// <summary><see cref="IsClearableRock(string)"/> for a rock or the fractured copy a carve or a pickaxe left of one
    /// (<see cref="PolicyNames"/>): the one way a rock saved under either name is recognised.</summary>
    public static bool IsClearableRock(string name, IReadOnlyDictionary<string, List<string>> fracturedFrom)
    {
        foreach (string judged in PolicyNames(name, fracturedFrom))
            if (IsClearableRock(judged)) return true;
        return false;
    }

    /// <summary>A natural boulder (or copper or silver deposit) the clearing takes: in every biome alike, so a rock at a biome border is judged as its road's.</summary>
    public static bool CanClear(string name, bool registeredVegetation,
        bool protectedLocation, bool playerPiece, bool hasNetworkView, bool validView) =>
        IsNaturalBoulder(name) && registeredVegetation && Free(protectedLocation, playerPiece, hasNetworkView, validView);

    /// <summary>The automatic pass (RoadRockClearing) clears Mistlands rocks and cliffs as well as boulders.</summary>
    public const bool PassClearsMistlandsRocks = true;
    public const bool PassClearsMistlandsCliffs = true;

    /// <summary>
    /// Whether the automatic rock clearing takes a rock of the world's own vegetation standing on a road, in any biome:
    /// the rule of <see cref="CanClear"/> and <see cref="CanClearMistlands"/> for a rock no player or location holds.
    /// The one owner of which rocks a road clears or carves (docs/OWNERS.md).
    /// </summary>
    public static bool ClearingTakes(string name) =>
        IsNaturalBoulder(name) || IsMistlandsRock(name, PassClearsMistlandsRocks, PassClearsMistlandsCliffs);

    // Mistlands rocks and cliffs are recognised separately: the cliffs are
    // outcrops tens of metres across, not boulders.
    public static bool IsMistlandsBoulder(string name) => MistlandsBoulders.Contains(name);
    public static bool IsMistlandsCliff(string name) => MistlandsCliffs.Contains(name);
    public static bool IsMistlandsRock(string name, bool rocks, bool cliffs) =>
        (rocks && IsMistlandsBoulder(name)) || (cliffs && IsMistlandsCliff(name));

    /// <summary>A Mistlands rock (with <paramref name="rocks"/>) or cliff (with <paramref name="cliffs"/>) the clearing takes,
    /// in every biome alike.</summary>
    public static bool CanClearMistlands(string name, bool rocks, bool cliffs, bool registeredVegetation,
        bool protectedLocation, bool playerPiece, bool hasNetworkView, bool validView) =>
        IsMistlandsRock(name, rocks, cliffs) && registeredVegetation && Free(protectedLocation, playerPiece, hasNetworkView, validView);
}
