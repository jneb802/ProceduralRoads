using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Bridges as a structure source: the ruined bridges at the network's recorded crossings, each in its kit
/// (<see cref="KitFor"/>), chosen when it is first built (<see cref="ChooseKit"/>), and laid as its pieces were solved
/// when its first zone was built (<see cref="Build"/>). Pure logic.
/// </summary>
public sealed partial class BridgeStructures : IStructureSource
{
    public string LogTag => "[BRIDGES]";

    public IEnumerable<StructurePiece> Plan(WorldGenerator world, int seed)
    {
        foreach (List<StructurePiece> site in PlanWork(world, seed).ToEnd())
            foreach (StructurePiece piece in site)
                yield return piece;
    }

    /// <summary><see cref="Plan"/>'s work, a crossing site an item (StructurePlans.PlanSteps).</summary>
    internal static RoadParallel.SideWork<RoadCrossing, List<StructurePiece>> PlanWork(WorldGenerator world, int seed)
    {
        List<RoadCrossing> sites = BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings()).ToList();
        // A generation stores its roads uncounted: nothing is taken from before it, or kept from within it.
        if (RoadNetworkGenerator.IsGenerating) return new(sites, c => PlanCrossing(c, world, seed));
        RoadRules rules = RoadRules.OfNetwork;
        var before = ReferenceEquals(s_keptIn.world, world) && rules.LaysTheSame(s_keptIn.rules) ? s_kept : null;
        var kept = new System.Collections.Concurrent.ConcurrentDictionary<RoadCrossing, KeptPlan>();
        s_keptIn = (world, rules);
        s_kept = kept;
        return new(sites, c =>
        {
            if (before == null || !before.TryGetValue(c, out KeptPlan? plan) || !plan.Stands(c))
            {
                plan = new KeptPlan(c);
                plan.Pieces = PlanCrossing(c, world, seed);
            }
            kept[c] = plan;
            return plan.Pieces;
        });
    }

    /// <summary>A crossing's planned pieces, with what they were planned from: the crossing as it was, its site as saved, its
    /// bridge-job state, and what is round it.</summary>
    private sealed class KeptPlan
    {
        private readonly StructureEnds.CrossingFields m_crossing;
        private readonly BuiltBridge? m_saved;
        private readonly JobPlanKey m_job;
        private readonly RoadStairRuns.Surroundings m_near;
        internal List<StructurePiece> Pieces = null!;

        internal KeptPlan(RoadCrossing crossing)
        {
            m_near = new(BoxOf(crossing));
            m_crossing = StructureEnds.CrossingFields.Of(crossing);
            m_saved = BuiltBridges.Of(crossing);
            m_job = JobPlanKey.Of(crossing);
        }

        /// <summary>Whether they are what planning <paramref name="crossing"/> now would give: nothing of it, its bridge-job
        /// state, or near it changed.</summary>
        internal bool Stands(RoadCrossing crossing) =>
            m_near.Stand
            && ReferenceEquals(m_saved, BuiltBridges.Of(crossing))
            && m_job.Equals(JobPlanKey.Of(crossing))
            && m_crossing.SameButIsland(StructureEnds.CrossingFields.Of(crossing));
    }

    private readonly struct JobPlanKey : IEquatable<JobPlanKey>
    {
        private readonly bool m_hasJob;
        private readonly BridgeJobStatus m_status;
        private readonly bool m_leaveAbutments;

        private JobPlanKey(bool hasJob, BridgeJobStatus status, bool leaveAbutments)
        {
            m_hasJob = hasJob;
            m_status = status;
            m_leaveAbutments = leaveAbutments;
        }

        internal static JobPlanKey Of(RoadCrossing crossing)
        {
            BridgeJobRecord? job = BridgeJobRegistry.FindForCrossing(crossing);
            return job == null ? default : new JobPlanKey(true, job.Status, job.LeaveAbutments);
        }

        public bool Equals(JobPlanKey other) =>
            m_hasJob == other.m_hasJob
            && m_status == other.m_status
            && m_leaveAbutments == other.m_leaveAbutments;

        public override bool Equals(object? obj) => obj is JobPlanKey other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                int h = m_hasJob ? 17 : 31;
                h = h * 31 + (int)m_status;
                h = h * 31 + (m_leaveAbutments ? 1 : 0);
                return h;
            }
        }
    }

    /// <summary>How far past its banks and ends a structure in any kit reaches at most: the bay its deck runs on over a bank
    /// (DvergrViaduct.BayDeckReach), an end's most steps (StructureEnds.MostEndSteps, one past them where the ground asks more), and
    /// its widest half deck with the pieces standing out from it.</summary>
    private const float ReachRound = DvergrViaduct.BayDeckReach + (RoadConstants.EndStepsMost + 1) * StairLayout.PieceRun + DvergrViaduct.HalfWidth + 5f;

    /// <summary>The box a crossing's structure stands in, from its crossing alone (nothing solved): its banks and ends, half its width
    /// and <see cref="ReachRound"/> round them.</summary>
    internal static (Vector2 low, Vector2 high) BoxOf(RoadCrossing c)
    {
        Vector2 low = c.FromBank, high = c.FromBank;
        foreach (Vector2? at in new[] { c.ToBank, c.FromLand, c.ToLand, c.FromEnd?.Edge, c.ToEnd?.Edge })
            if (at is Vector2 p)
            {
                low = new Vector2(Mathf.Min(low.x, p.x), Mathf.Min(low.y, p.y));
                high = new Vector2(Mathf.Max(high.x, p.x), Mathf.Max(high.y, p.y));
            }
        var round = new Vector2(c.Width * 0.5f + ReachRound, c.Width * 0.5f + ReachRound);
        return (low - round, high + round);
    }

    /// <summary>The bridges' plans of the last <see cref="PlanWork"/>, and the world and rules they were made in.</summary>
    private static volatile System.Collections.Concurrent.ConcurrentDictionary<RoadCrossing, KeptPlan> s_kept = new();
    private static (WorldGenerator? world, RoadRules? rules) s_keptIn;

    /// <summary>No plan is taken again (StructurePlans.ForgetKept).</summary>
    internal static void ForgetPlans()
    {
        s_kept = new();
        s_keptIn = default;
    }

    /// <summary>Plans a single crossing site into its held-whole pieces with its <see cref="PlannedSite"/> attached.</summary>
    internal static List<StructurePiece> PlanCrossing(RoadCrossing crossing, WorldGenerator world, int seed) =>
        PlanCrossing(crossing, world, seed, RoadRules.OfNetwork);

    /// <inheritdoc cref="PlanCrossing(RoadCrossing, WorldGenerator, int)"/>
    internal static List<StructurePiece> PlanCrossing(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules)
    {
        List<StructurePiece> bridge = PlannedPieces(crossing, world, seed, rules);
        // Held back whole by every zone its pieces' bodies reach (StructurePlans.HoldWhole); started by the zones they are
        // laid in, debris on the riverbed not counted.
        StructurePlans.HoldWhole(bridge);
        var bridgeZones = new HashSet<Vector2s>();
        foreach (StructurePiece piece in bridge)
            if (piece.Kind != StructurePieceKind.Debris)
                bridgeZones.Add(ZoneSystem.GetZone(piece.Position));
        RoadCrossing site = crossing;
        var planned = new PlannedSite(bridge, () => BuiltBridges.Of(site) != null, w => Build(site, w, w.GetSeed(), RoadRules.OfNetwork, bridge), bridgeZones);
        foreach (StructurePiece piece in bridge)
            piece.Site = planned;
        return bridge;
    }

    /// <summary>The kits a crossing is built in (<see cref="KitFor"/>). The numbers are the crossings record's (stored
    /// as the number and one, <see cref="RoadNetworkPersistence"/>): fixed, never reused; 0 names no kit.</summary>
    public enum Kit
    {
        /// <summary>A crossing with a deck whose material kit is chosen when it is first built (<see cref="ChooseKit"/>): the
        /// network saved its shape (deck, ends, ship's way), not its kit. Stored as -1.</summary>
        Undecided = -1,
        /// <summary>The Dvergr harbour pier's wooden pieces (<see cref="DvergrWoodBridge"/>): a Mistlands bridge that is not a
        /// viaduct, and a Mistlands ford's spanned footbridge.</summary>
        DvergrWood = 1,
        /// <summary>The Dvergr viaduct (<see cref="DvergrViaduct"/>): the network's kind of crossing as well as its kit, so
        /// decided with the network (<see cref="DecideKind"/>).</summary>
        DvergrViaduct = 2,
        /// <summary>The railed wooden kit on 2 m bays (<see cref="BridgeLayout.Rail"/>): a bridge or a ford's span outside
        /// the Mistlands.</summary>
        WoodRail = 3,
        /// <summary>The railed wooden kit on 4 m bays with braces (<see cref="BridgeLayout.Braced"/>): a bridge or a ford's
        /// span outside the Mistlands.</summary>
        WoodBraced = 4,
        /// <summary>The stone kit (<see cref="BridgeLayout.SolveStone"/>): a bridge or a ford's span from the Black Forest on,
        /// where it fits (<see cref="BridgeLayout.StoneFits"/>).</summary>
        Stone = 5,
    }

    /// <summary>The material kits this build has, in their fixed order, a new kit last: those a crossing not yet built may
    /// be built in (<see cref="KitsThatFit"/>). The viaduct is not among them: it is a kind of crossing the network
    /// decides.</summary>
    public static readonly IReadOnlyList<Kit> Installed = new[] { Kit.DvergrWood, Kit.WoodRail, Kit.WoodBraced, Kit.Stone };

    /// <summary>
    /// A crossing's kind decided as it is stored with the network, once: a viaduct (<see cref="DvergrViaduct.Applies"/>),
    /// whose deck height and ends are its own, keeps the viaduct as its kit; any other crossing with a deck is saved
    /// <see cref="Kit.Undecided"/>, its kit chosen when it is first built (<see cref="ChooseKit"/>); a wading or raised ford
    /// has none. A crossing that has a kit already (one it shares with the crossing it snapped to) keeps it.
    /// </summary>
    public static void DecideKind(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null || crossing.Kit.HasValue || !HasDeck(crossing)) return;
        crossing.Kit = IsViaduct(crossing, world, rules) ? Kit.DvergrViaduct : Kit.Undecided;
    }

    /// <summary>
    /// A crossing's kit chosen as its pieces are first built, by the server (<see cref="StructurePlacement"/>, or a manual
    /// road's append): the kit <see cref="KitFor"/> picks among the kits installed now, saved on every record of the site
    /// (<see cref="BridgeLayout.DistinctSites"/>), so its other zones, later visits, every player and the repair report
    /// read the same. A crossing with its kit keeps it, whatever kits are installed later. Whether a kit was chosen now.
    /// </summary>
    public static bool ChooseKit(RoadCrossing crossing, WorldGenerator world, IEnumerable<RoadCrossing> network, RoadRules rules) =>
        ChooseKit(crossing, world, network, Installed, rules);

    internal static bool ChooseKit(RoadCrossing crossing, WorldGenerator world, IEnumerable<RoadCrossing> network, IReadOnlyList<Kit> installed, RoadRules rules)
    {
        if (crossing == null || Chosen(crossing.Kit) || world == null) return false;
        return KitAmong(crossing, world, installed, rules) is Kit kit && KeepKit(crossing, kit, network);
    }

    /// <summary>A kit saved on a crossing not built yet and every record of its site (<see cref="ChooseKit"/>): the kit its
    /// pieces were solved in. A crossing with its kit keeps it, but for the kit its pieces were <paramref name="built"/> in
    /// (<see cref="ChooseKits"/>): the support rule's response to its saved kit read again (<see cref="KitAmong"/>) is the
    /// kit it stands in. Whether it was saved now.</summary>
    internal static bool KeepKit(RoadCrossing crossing, Kit kit, IEnumerable<RoadCrossing> network, bool built = false)
    {
        if (crossing == null || !Chosen(kit) || crossing.Kit == kit || (Chosen(crossing.Kit) && !built)) return false;
        crossing.Kit = kit;
        foreach (RoadCrossing other in network)
            if (other != crossing && (built || !Chosen(other.Kit)) && RoadCrossing.SameBanks(other, crossing, BridgeLayout.SameSiteRadius))
                other.Kit = kit;
        return true;
    }

    /// <summary>How far a kit's structure stands over its walking surface beside the ship's way, which the ship's way
    /// measures from the deck's underside up (<see cref="BridgeLayout.NavigationChannel"/>), the same for every kit: the
    /// railed kits' handrail (<see cref="BridgeLayout.RailHeight"/>, the beam's measured top over it, <see cref="BridgeLayout.BeamTop"/>), the stone kit's top
    /// course (<see cref="BridgeLayout.StoneRailOverDeck"/>), the Dvergr wood kit's piles and their mist lights
    /// (<see cref="DvergrWoodBridge.TopOverDeck"/>), the viaduct's parapet arches (<see cref="DvergrViaduct.TopOverDeck"/>).</summary>
    public static float TopOverDeck(Kit kit) => kit switch
    {
        Kit.WoodRail or Kit.WoodBraced => BridgeLayout.RailHeight + BridgeLayout.BeamTop,
        Kit.Stone => BridgeLayout.StoneRailOverDeck,
        Kit.DvergrWood => DvergrWoodBridge.TopOverDeck,
        Kit.DvergrViaduct => DvergrViaduct.TopOverDeck,
        _ => 0f,
    };

    /// <summary>How far a kit's deck reaches under its walking surface, to its underside, as the ship's way measures it
    /// (<see cref="BridgeLayout.NavigationChannel"/>): the railed kits' beams (<see cref="BridgeLayout.DeckDepth"/>), the stone
    /// kit's floor and its arches' tall ends (<see cref="BridgeLayout.StoneDeckDepth"/>), the Dvergr wood kit's planks and
    /// stringers (<see cref="DvergrWoodBridge.DeckDepth"/>), the viaduct's course down to its floors
    /// (<see cref="DvergrViaduct.FloorDrop"/>). The one owner of the ground under a deck (docs/OWNERS.md).</summary>
    public static float DeckDepth(Kit kit) => kit switch
    {
        Kit.WoodRail or Kit.WoodBraced => BridgeLayout.DeckDepth,
        Kit.Stone => BridgeLayout.StoneDeckDepth,
        Kit.DvergrWood => DvergrWoodBridge.DeckDepth,
        Kit.DvergrViaduct => DvergrViaduct.FloorDrop,
        _ => 0f,
    };

    /// <summary>The deepest deck a crossing may be built in, the envelope every kit lays its deck within (as
    /// <see cref="DeckHalfWidth"/>), asked without choosing a kit: its saved kit's, a viaduct's, else the deepest of the kits
    /// that fit it (<see cref="KitsThatFit"/>). 0 where none does. The one owner of the ground under a deck (docs/OWNERS.md).</summary>
    public static float DeckDepth(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (Chosen(crossing.Kit)) return DeckDepth(crossing.Kit!.Value);
        if (IsViaduct(crossing, world, rules)) return DeckDepth(Kit.DvergrViaduct);
        float depth = 0f;
        foreach (Kit kit in KitsThatFit(crossing, world, rules)) depth = Mathf.Max(depth, DeckDepth(kit));
        return depth;
    }

    /// <summary>
    /// The ground under a crossing's deck, as cuts of <paramref name="reach"/> (RoadNetworkGenerator.CrossingGround.Cuts):
    /// from each end's edge in to the deck's middle, one every <see cref="RoadCrossingDetector.DeckLineStep"/>, at the deck's
    /// underside (the end's walking surface less <see cref="DeckDepth(RoadCrossing, WorldGenerator)"/>), and nearer the
    /// edge no lower than the cut's batter (<see cref="RoadTerrainModifier.CutBatterSlope"/>) climbs back to the walking
    /// surface at the edge. So no ground stands over a deck's underside but the wedge its batter leaves inside the deck's
    /// first metre or so, under its walking surface, and the road before the edge keeps its height. A cut only lowers:
    /// over water, or where the ground already lies lower, it changes nothing. The road run on under an end met level, at
    /// its walking surface (StructureEnds.JoinOverlap), is cut down here too. The one owner of the ground under a deck
    /// (docs/OWNERS.md), every kit's and the viaduct's.
    /// </summary>
    public static List<Vector3> GroundUnderDeck(RoadCrossing crossing, WorldGenerator world, float reach, RoadRules rules)
    {
        var cuts = new List<Vector3>();
        if (!HasDeck(crossing)) return cuts;
        var (near, far) = Ends(crossing, world, rules);
        if (!near.IsStructure || !far.IsStructure) return cuts;
        float depth = DeckDepth(crossing, world, rules);
        float half = Vector2.Distance(near.Edge, far.Edge) * 0.5f;
        foreach (StructureEnds.End end in new[] { near, far })
            for (float along = RoadCrossingDetector.DeckLineStep; along <= half + 1e-3f; along += RoadCrossingDetector.DeckLineStep)
            {
                float down = Mathf.Min(depth, (along - reach) * RoadTerrainModifier.CutBatterSlope);
                if (down <= 0f) continue;
                Vector2 at = end.Edge + end.Up * along;
                cuts.Add(new Vector3(at.x, end.Height - down, at.y));
            }
        return cuts;
    }

    /// <summary>Whether a crossing's saved kit is one it is built in: not none, not <see cref="Kit.Undecided"/>.</summary>
    public static bool Chosen(Kit? kit) => kit is Kit k && k != Kit.Undecided;

    /// <summary>
    /// The one owner of a crossing's kit: the kit saved with it (<see cref="ChooseKit"/>, or a record that stored one when
    /// it was generated; read again by the support rule where its bridge is solved again, <see cref="KitAmong"/>), else the
    /// kit its first build picks among the kits installed now. A Dvergr viaduct where the
    /// network made it one (<see cref="IsViaduct"/>). Else a crossing with a deck is built in one of the installed kits
    /// that fit its saved shape (<see cref="KitsThatFit"/>), at even odds by the world seed and the crossing
    /// (<see cref="BridgeLayout.PickKit{T}"/>): in the Mistlands the Dvergr pier's wooden pieces (its piles stack down to
    /// the ground at any height); elsewhere the two railed kits, which fit at any height and over any span (a station whose
    /// column would stand over the wood support ceiling has none, and a free span has none in its channel,
    /// <see cref="BridgeLayout.SolveRailed"/>), and the stone kit outside the Meadows where it fits. A ford laid as a span
    /// (<see cref="FordStyle.Span"/>, the short low footbridge) takes its kit by the same rule as a bridge. A wading or
    /// raised ford is road and has no kit (null), nor has a crossing without a world to read. Each kit's fit is a cheap
    /// estimate (the stone kit's <see cref="BridgeLayout.StoneFits"/>, the wooden kits' measured ceiling,
    /// <see cref="BridgeSupport.MeasuredCeiling"/>): the bridge the drawn kit would lay is read by the game's support rule
    /// first (<see cref="CheckSupport"/>, as laid and as repaired), and one the rule breaks a piece of, in any kit, is not built in
    /// that kit: another kit that fits is drawn by the same rule and read the same way, else none (the kit's response,
    /// docs/OWNERS.md, a structure's final support). One not read, the ground under a piece of it not known, is no verdict:
    /// the estimate's stands.
    /// <para>Only <see cref="Solve"/> reads which of these kits: every kit fills the envelope the network saved (deck
    /// height, width, ends, ship's way), so <see cref="DeckHeight"/>, <see cref="DeckHalfWidth"/>, <see cref="Ends"/> and
    /// the generator ask only whether it is a viaduct.</para>
    /// </summary>
    public static Kit? KitFor(RoadCrossing crossing, WorldGenerator world, RoadRules rules) => KitAmong(crossing, world, Installed, rules);

    /// <summary>
    /// The mounds a crossing's road stores for its stone bridge (RoadNetworkGenerator.GroundOf): where the stone kit belongs
    /// (<see cref="Fits"/> but for its estimate) and is past its limits only by what mounds under its piers and footings
    /// make up (<see cref="BridgeLayout.StoneMounds"/>), and with the stone kit among those that fit it is the kit drawn
    /// (<see cref="BridgeLayout.PickKit"/>, as <see cref="KitFor"/> draws it once it is built on that ground). None for a
    /// viaduct, a crossing whose kit is chosen, or one the stone kit fits without them. The bridge on them is read by the
    /// support rule before its kit is chosen, as any stone bridge (<see cref="CheckSupport"/>).
    /// </summary>
    internal static List<StructureGround.Mound> StoneMounds(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        var none = new List<StructureGround.Mound>();
        if (crossing == null || world == null || Chosen(crossing.Kit) || !HasDeck(crossing) || IsViaduct(crossing, world, rules)) return none;
        if (InMistlands(crossing, world) || !LeansTo(crossing, world, StairKit.StoneOverWoodBelongs) || BridgeLayout.StoneFits(crossing, world, rules)) return none;
        if (BridgeLayout.StoneMounds(crossing, world, rules) is not { Count: > 0 } mounds) return none;
        var fit = new List<Kit>();
        foreach (Kit kit in Installed)
            if (kit == Kit.Stone || Fits(kit, crossing, world, rules)) fit.Add(kit);
        return BridgeLayout.PickKit(crossing, world.GetSeed(), fit) == Kit.Stone ? mounds : none;
    }

    /// <summary><see cref="KitFor"/> with these kits installed.
    /// <para>A crossing whose kit is saved (<see cref="ChooseKit"/>) is laid as saved where its bridge is
    /// (<see cref="BuiltBridges"/>: its pieces, and the ground they were solved on held under them,
    /// <see cref="StructureGround.Held"/>, which every terrain write and finished-ground reader levels to): its saved kit,
    /// the one its record was laid in. Where no record holds that ground (none saved yet, or forgotten for a respawn), its saved kit's bridge is
    /// solved again on the ground as it stands now, which may have been lowered since (a road cut under a pier, the stone
    /// kit's courses stopped at its limit short of the ground), so it is read by the support rule as at kit choice and
    /// responded to the same way (<see cref="Respond"/>): the saved kit where the rule does not break it, else another kit
    /// that fits, else none; the kit it is built in is saved as its pieces go out (<see cref="ChooseKits"/>). Every kit the
    /// rule answers alike, stone and wooden; the viaduct reads its own at every solve (<see cref="DvergrViaduct.Solve"/>).</para></summary>
    internal static Kit? KitAmong(RoadCrossing crossing, WorldGenerator world, IReadOnlyList<Kit> installed, RoadRules rules, bool say = true)
    {
        if (crossing == null) return null;
        if (crossing.Kit is Kit stored && stored != Kit.Undecided)
        {
            if (stored == Kit.DvergrViaduct || world == null) return stored;
            if (BuiltBridges.Of(crossing) != null) return stored;
            return Respond(crossing, world, stored, KitsThatFit(crossing, world, installed, rules), rules, saved: true, say);
        }
        if (!HasDeck(crossing)) return null;
        if (IsViaduct(crossing, world, rules)) return Kit.DvergrViaduct;
        if (world == null) return null;
        if (Draw(crossing, world, installed, rules) is not (Kit pick, var fit)) return null;
        return Respond(crossing, world, pick, fit, rules, say: say);
    }

    /// <summary>The draw among the kits that fit a crossing not built yet (<see cref="KitsThatFit"/>, <see cref="BridgeLayout.PickKit"/>),
    /// before the support rule reads the bridge drawn: the one draw <see cref="KitAmong"/> responds to and <see cref="Drawn"/> reads.
    /// A crossing whose ends are met by flights (StructureEnds.EndFlightKit) is drawn and answered among the kits that fit whose stairs
    /// are that flight's kit (<see cref="StairKitOf"/>, else StructureEnds.BiomeFlightKit): a stone or black marble flight never at a
    /// wooden kit's end, a wooden kit's own flight never at a stone bridge's, so where none of
    /// those fits or holds it is built in no kit (reject, never protect). Null where none fits.</summary>
    private static (Kit pick, IReadOnlyList<Kit> fit)? Draw(RoadCrossing crossing, WorldGenerator world, IReadOnlyList<Kit> installed, RoadRules rules)
    {
        IReadOnlyList<Kit> fit = KitsThatFit(crossing, world, installed, rules);
        if (StructureEnds.EndFlightKit(crossing) is StairKit flown)
            fit = fit.Where(k => (StairKitOf(k) ?? StructureEnds.BiomeFlightKit(crossing, world, rules)) == flown).ToList();
        return fit.Count == 0 ? null : (BridgeLayout.PickKit(crossing, world.GetSeed(), fit), fit);
    }

    /// <summary>
    /// The kit a crossing is drawn in before its bridge is read by the support rule (<see cref="KitAmong"/> without
    /// <see cref="Respond"/>, which reads the solved bridge and so its ends): its saved kit, a viaduct's, else the one
    /// <see cref="Draw"/> gives; null where none fits or it has no deck. What a structure's ends read while they are met
    /// (StructureEnds.FlightKit: a wooden kit's ends up are flights in its own stair kit), before the ends its
    /// bridge is solved to exist.
    /// </summary>
    internal static Kit? Drawn(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null) return null;
        if (Chosen(crossing.Kit)) return crossing.Kit;
        if (!HasDeck(crossing)) return null;
        if (IsViaduct(crossing, world, rules)) return Kit.DvergrViaduct;
        if (world == null) return null;
        return Draw(crossing, world, Installed, rules)?.pick;
    }

    /// <summary>The wooden kits (their ends up are flights in their own stair kits, <see cref="StairKitOf"/>,
    /// never a stone or black marble flight): the railed kits and the Dvergr wood kit.</summary>
    public static bool IsWood(Kit? kit) => kit is Kit.WoodRail or Kit.WoodBraced or Kit.DvergrWood;

    /// <summary>A bridge or viaduct kit's own stair kit, its ends' flights laid in (StructureEnds.FlightKit): the railed kits'
    /// <see cref="StairKit.Wood"/>, the Dvergr wood kit's <see cref="StairKit.DvergrWood"/>, and the Dvergr viaduct's
    /// <see cref="StairKit.BlackMarble"/> (its stepped black marble parapet); null for stone bridges (chosen by biome).</summary>
    internal static StairKit? StairKitOf(Kit? kit) => kit switch
    {
        Kit.WoodRail or Kit.WoodBraced => StairKit.Wood,
        Kit.DvergrWood => StairKit.DvergrWood,
        Kit.DvergrViaduct => StairKit.BlackMarble,
        _ => null,
    };

    /// <summary>
    /// Whether a crossing with a deck is built in no kit (docs/OWNERS.md, a structure's final support): its kit read as at kit
    /// choice (<see cref="KitAmong"/>, its record not said: that is its build's) is none, the support rule breaking a piece of
    /// the bridge of every kit that fits it; or it is a viaduct, which reads its own (<see cref="KitAmong"/> keeps its kit), and
    /// the viaduct's own solve refuses it, laying nothing (<see cref="DvergrViaduct.Refuses"/>). Not one whose reading was not
    /// made for ground not known under a piece (the estimate's kit stands, a viaduct's pieces stand unread): ground not known
    /// is never a verdict. A stone bridge drawn on
    /// the mounds its road stores (<see cref="StoneMounds"/>) is read on them as at its first build: the network asks inside
    /// RoadTerrainModifier.AsStored, the road's mound points in the ground (RoadNetworkGenerator.WithNoKit), so it needs no
    /// exemption. What the network asks of a crossing before it keeps a road over it (RoadNetworkGenerator.WithNoKit): a road is never
    /// stored over a deck with no structure, nor up to a viaduct that lays nothing.
    /// </summary>
    internal static bool BuiltInNoKit(RoadCrossing crossing, WorldGenerator world, RoadRules rules) =>
        BuiltInNoKit(crossing, world, rules, out _);

    /// <inheritdoc cref="BuiltInNoKit(RoadCrossing, WorldGenerator, RoadRules)"/>
    /// <param name="kit">The kit it reads it built in (null for none): the one its final check's record of clips reports
    /// (RoadNetworkGenerator.WithNoKit, NetworkGround.ClipsLaid).</param>
    internal static bool BuiltInNoKit(RoadCrossing crossing, WorldGenerator world, RoadRules rules, out Kit? kit)
    {
        kit = null;
        if (!HasDeck(crossing) || world == null) return false;
        kit = KitAmong(crossing, world, Installed, rules, say: false);
        if (kit == Kit.DvergrViaduct && DvergrViaduct.Refuses(crossing, world, world.GetSeed(), rules)) { kit = null; return true; }
        return kit == null;
    }

    /// <summary>
    /// The builder's response to the support rule over <paramref name="pick"/>'s bridge (docs/OWNERS.md, a structure's final
    /// support): read (<see cref="CheckSupport"/>); where the rule breaks a piece of it, another of <paramref name="fit"/> is
    /// drawn (<see cref="BridgeLayout.PickKit"/>) and read the same way, until one the rule does not break or none is left
    /// (null). A reading not made (ground not known under a piece) is no verdict: the kit read stands. The record is the
    /// first candidate's, with what was built in the end (<see cref="SaySupport"/>); a <paramref name="saved"/> kit read again
    /// says its own, once. The kit drawn at kit choice and a saved kit solved again (<see cref="KitAmong"/>) are answered by
    /// this one response; asked before a road is stored (<see cref="BuiltInNoKit"/>), it says nothing (<paramref name="say"/>).
    /// </summary>
    private static Kit? Respond(RoadCrossing crossing, WorldGenerator world, Kit pick, IReadOnlyList<Kit> fit, RoadRules rules, bool saved = false, bool say = true)
    {
        SupportCheck check = CheckSupport(crossing, world, pick, rules);
        // Every kit's admission is a cheap estimate: the bridge it would lay is read by the game's support rule before it is
        // chosen, and where the rule breaks a piece of it, in any kit, another kit that fits is drawn and read, until one the
        // rule does not break or none is left. A reading not made (ground not known under a piece) is no verdict: the
        // estimate's stands. The record is the drawn candidate's, with what was built in the end.
        // The wooden kits are answered as the stone one: read in game (Valheim 1.0.21, a dedicated server, both railed kits as
        // the solve lays them, their deck 13, 15 and 17 m over the lowest ground), the game holds a tall wooden bridge as
        // built far over the rule's reading (WearNTear's support cache keeps what a piece first read off pieces laid after
        // it), but after its zone unloads and loads its readings fall to about the rule's, and it broke three pieces of the
        // braced bridge 15 m tall, each one the rule breaks and none the rule holds. The rule reads the game's state after a
        // reload, the one a bridge must stand in.
        Kit? built = pick;
        var rest = new List<Kit>(fit);
        for (SupportCheck read = check; read.Breaks;)
        {
            rest.Remove(read.Kit);
            built = rest.Count == 0 ? null : BridgeLayout.PickKit(crossing, world.GetSeed(), rest);
            if (built is not Kit other) break;
            read = CheckSupport(crossing, world, other, rules);
        }
        if (say)
            SaySupport(crossing, check, !check.Breaks ? "built" : built is Kit k ? $"refused, built in {k}" : "refused, no kit", saved);
        return built;
    }

    // ------------------------------------------- what a planned bridge lacks

    /// <summary>What a crossing's last plan lacks (<see cref="Lack"/>), until it is told.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoadCrossing, Lack> s_lacks = new();
    /// <summary>The bridges told of, by their banks and whether all of it was missing: once each until the next generation
    /// (<see cref="ForgetTold"/>).</summary>
    private static readonly HashSet<(Vector2 from, Vector2 to, bool missing)> s_told = new();

    /// <summary>Set while roads join the network that may yet be taken back (a manual road's append, a background island's publish):
    /// nothing is told until they are in. Main thread.</summary>
    internal static bool HoldTelling;

    /// <summary>A line for a server's owner: a bridge of the network that is not built (<see cref="Missing"/>), or not whole.</summary>
    private sealed class Lack
    {
        internal readonly string Line;
        internal readonly bool Missing;
        internal Lack(string line, bool missing) { Line = line; Missing = missing; }
    }

    /// <summary>The pieces a crossing of the network is planned with (<see cref="PiecesOf"/>), what they lack kept to be told once the
    /// crossing is in the published network (<see cref="TellLacks"/>). A crossing only tried by a search is never planned.
    /// Honors <see cref="BridgeJobRegistry"/> status so open/claimed jobs lay only their ruin, completed jobs lay nothing,
    /// and restored jobs lay the complete bridge.</summary>
    internal static List<StructurePiece> PlannedPieces(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules)
    {
        BridgeJobRecord? job = BridgeJobRegistry.FindForCrossing(crossing);
        if (job != null)
        {
            if (job.Status == BridgeJobStatus.Completed)
                return new List<StructurePiece>();
            if (job.Status == BridgeJobStatus.Restored)
                return BuiltBridges.Of(crossing)?.PiecesFor(crossing) ?? RestoredPieces(crossing, world, seed, rules);
            List<StructurePiece> basePieces;
            if (BuiltBridges.Of(crossing) is BuiltBridge builtJob)
            {
                basePieces = builtJob.PiecesFor(crossing);
            }
            else
            {
                basePieces = Solve(crossing, world, seed, weathered: true, rules, out Lack? jobLack);
                lock (s_told)
                {
                    s_lacks.Remove(crossing);
                    if (jobLack != null) s_lacks.Add(crossing, jobLack);
                }
            }
            return ApplyJobRuin(basePieces, job);
        }
        if (BuiltBridges.Of(crossing) is BuiltBridge built) return built.PiecesFor(crossing);
        List<StructurePiece> pieces = Solve(crossing, world, seed, StructureWear.Enabled(rules), rules, out Lack? lack);
        lock (s_told)
        {
            s_lacks.Remove(crossing);
            if (lack != null) s_lacks.Add(crossing, lack);
        }
        return pieces;
    }

    /// <summary>Tells what the bridges of <paramref name="network"/> lack, one line a bridge, as they were last planned. The one place it
    /// is told: as the plans are made (StructurePlans), and once a background island or a manual road is in the network
    /// (<see cref="HoldTelling"/> until then). One of an island still hidden waits for its publish.</summary>
    internal static void TellLacks(IEnumerable<RoadCrossing> network)
    {
        if (HoldTelling) return;
        var log = ProceduralRoadsPlugin.ProceduralRoadsLogger;
        foreach (RoadCrossing crossing in network)
        {
            if (crossing.Invalid || CrossIslandReads.IsHidden(crossing.Island)) continue;
            lock (s_told)
            {
                if (!s_lacks.TryGetValue(crossing, out Lack? lack)) continue;
                s_lacks.Remove(crossing);
                if (!s_told.Add((crossing.FromBank, crossing.ToBank, lack.Missing))) continue;
                if (lack.Missing) log?.LogWarning(lack.Line);
                else log?.LogInfo(lack.Line);
            }
        }
    }

    /// <summary>A new generation tells of its bridges afresh.</summary>
    internal static void ForgetTold() { lock (s_told) s_told.Clear(); }

    /// <summary>The calibration record of one selected candidate (docs/OWNERS.md, a structure's final support): its kit, the cheap
    /// estimate's verdict and margin, the support rule's reading of the same pieces, and what the builder did, said once per
    /// crossing. <paramref name="readAgain"/>: a saved kit's record read again (<see cref="KitAmong"/>). It decides nothing.</summary>
    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    internal static void SaySupport(RoadCrossing crossing, SupportCheck check, string response, bool readAgain = false) => SayTheSupport(crossing, check, response, readAgain);
    static partial void SayTheSupport(RoadCrossing crossing, SupportCheck check, string response, bool readAgain);

    /// <summary>
    /// One selected candidate's support read two ways (docs/OWNERS.md, a structure's final support): its kit's cheap estimate
    /// (<see cref="EstimateFits"/>, by <see cref="EstimateMargin"/> in <see cref="EstimateUnit"/>) and the game's support rule
    /// over the repairable complete layout and the pieces the kit lays on the finished ground (<see cref="FullRead"/>; not read, and why
    /// (<see cref="Unread"/>), where the kit's prefabs have no measured support data, <see cref="BuriedPieces.DataOf"/>, or
    /// where the ground under a piece is not known, <see cref="GroundNotKnown"/>): how many pieces it breaks
    /// (<see cref="Falling"/>) and the weakest share of its least (<see cref="Weakest"/>, <see cref="WeakestPrefab"/>).
    /// </summary>
    internal readonly struct SupportCheck
    {
        public readonly Kit Kit;
        public readonly bool EstimateFits;
        public readonly float EstimateMargin;
        public readonly string EstimateUnit;
        /// <summary>Why the support rule did not read it; null where it did.</summary>
        public readonly string? Unread;
        /// <summary>Whether it was not read because the ground under a piece is not known
        /// (<see cref="StructureGround.FirstOnUnknownGround"/>).</summary>
        public readonly bool GroundNotKnown;
        public readonly int Pieces, Falling;
        /// <summary>Pieces the rule reads as falling that touch a piece it does not read (<see cref="ViaductSupport.Held.ThroughUnread"/>):
        /// no verdict, neither in <see cref="Falling"/> nor in <see cref="Weakest"/>.</summary>
        public readonly int Unjudged;
        public readonly float Weakest;
        public readonly string WeakestPrefab;
        public SupportCheck(Kit kit, bool estimateFits, float estimateMargin, string estimateUnit, string? unread, bool groundNotKnown,
            int pieces, int falling, float weakest, string weakestPrefab, int unjudged = 0)
        {
            Kit = kit; EstimateFits = estimateFits; EstimateMargin = estimateMargin; EstimateUnit = estimateUnit; Unread = unread;
            GroundNotKnown = groundNotKnown; Pieces = pieces; Falling = falling; Weakest = weakest; WeakestPrefab = weakestPrefab;
            Unjudged = unjudged;
        }
        /// <summary>Whether the support rule read it.</summary>
        public bool FullRead => Unread == null;
        /// <summary>Whether the support rule read it and broke none of it.</summary>
        public bool Holds => FullRead && Falling == 0;
        /// <summary>Whether the support rule read it and broke a piece of it: the verdict a builder responds to. Not read is
        /// neither this nor <see cref="Holds"/>.</summary>
        public bool Breaks => FullRead && Falling > 0;
    }

    /// <summary>Why a kit's candidate is not read by the support rule where its prefabs have no measured support data.</summary>
    internal const string NoMeasuredData = "no measured support data";

    /// <summary>
    /// <paramref name="kit"/>'s candidate over <paramref name="crossing"/> read as <see cref="SupportCheck"/> says. The stone
    /// kit: its estimate <see cref="BridgeLayout.StoneFitMargin"/>; the bridge laid whole and ruined
    /// (<see cref="BridgeLayout.SolveStoneComplete"/>, <see cref="BridgeLayout.SolveStone"/>) read by the support rule on the
    /// finished ground (<see cref="ViaductSupport.Of(WorldGenerator, IReadOnlyList{StructurePiece})"/>, each piece
    /// from its measured data). Where the finished ground under any of those pieces is not known
    /// (<see cref="StructureGround.FirstOnUnknownGround"/>: a location placed after its roads, its ground not read yet) the rule
    /// does not read it: ground not known is never a verdict, so its estimate stands (<see cref="SupportCheck.GroundNotKnown"/>).
    /// The wooden kits (the railed kits, the Dvergr wood kit) the same way, complete as repaired and in the variant
    /// the builder lays (SolveIn, StructureWear.Enabled: ruined or whole with the navigation gap open); their estimate is the measured ceiling (<see cref="BridgeSupport.MeasuredCeiling"/>) against the pier
    /// height (<see cref="BridgeLayout.PierHeight"/>). The braces and the end stairs' stringers and handrails are read as their
    /// pitched boxes (<see cref="BuriedPieces.Measured.Pitched"/>); a piece whose measured data has no material (the end
    /// stairs, the mist lights) is not read.
    /// </summary>
    internal static SupportCheck CheckSupport(RoadCrossing crossing, WorldGenerator world, Kit kit, RoadRules rules)
    {
        int seed = world.GetSeed();
        bool fits;
        float spare;
        string unit;
        if (kit == Kit.Stone)
        {
            int? courses = BridgeLayout.StoneFitMargin(crossing, world, rules);
            fits = courses is int m && m >= 0;
            spare = courses ?? int.MinValue;
            unit = "course(s) or pillar(s) to spare";
        }
        else
        {
            fits = true;
            spare = BridgeLayout.RailedMaxColumn - BridgeLayout.PierHeight(crossing, world);
            unit = "m under the measured ceiling";
        }
        List<StructurePiece> whole = SolveCompleteIn(kit, crossing, world, seed, rules);
        List<StructurePiece> built = SolveIn(kit, crossing, world, seed, kit == Kit.Stone || StructureWear.Enabled(rules), rules, out _);
        var laid = new List<StructurePiece>(whole);
        laid.AddRange(built);
        if (StructureGround.FirstOnUnknownGround(laid, StructureGround.Vertices(world, rules)) is StructurePiece unknown)
            return new SupportCheck(kit, fits, spare, unit, System.FormattableString.Invariant(
                $"ground not known under its piece at ({unknown.Position.x:F1}, {unknown.Position.z:F1})"), true, 0, 0, float.NaN, "");
        var check = new List<ViaductSupport.Held>();
        check.AddRange(ViaductSupport.Of(world, whole, rules));
        check.AddRange(ViaductSupport.Of(world, built, rules));
        return Read(kit, fits, spare, unit, check);
    }

    /// <summary>A candidate's <see cref="SupportCheck"/> from its estimate and the support rule's reading.</summary>
    internal static SupportCheck Read(Kit kit, bool fits, float margin, string unit, IReadOnlyList<ViaductSupport.Held> held)
    {
        int falling = 0, unjudged = 0;
        float weakest = float.PositiveInfinity;
        string prefab = "";
        foreach (ViaductSupport.Held h in held)
        {
            // One the rule finds falling against a piece it does not read (an end stair) may be held
            // by that piece in the game: no verdict, counted apart.
            if (h.Falls && h.ThroughUnread) { unjudged++; continue; }
            if (h.Falls) falling++;
            if (h.Share < weakest) { weakest = h.Share; prefab = h.Piece.Prefab; }
        }
        return new SupportCheck(kit, fits, margin, unit, held.Count > 0 ? null : NoMeasuredData, false, held.Count, falling, weakest, prefab, unjudged);
    }

    /// <summary>Whether a crossing is a Dvergr viaduct: the network's kind, saved with it (<see cref="DecideKind"/>), or for a
    /// record saved without its kind or not yet stored, <see cref="DvergrViaduct.Applies"/>. Asked without choosing among
    /// the other kits: the deck height and the ends (<see cref="DeckHeight"/>, <see cref="Ends"/>) are the viaduct's or else
    /// every other kit's alike.</summary>
    public static bool IsViaduct(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null) return false;
        if (crossing.Kit is Kit stored) return stored == Kit.DvergrViaduct;
        return HasDeck(crossing) && DvergrViaduct.Applies(crossing, world, rules);
    }

    /// <summary>Whether a crossing is a structure with a deck, whatever its kit: a bridge, or a ford laid as a span (its
    /// footbridge). A wading or raised ford is road. The one test every rule about a crossing's deck, ends or the ground
    /// under them asks; a rule for bridges alone is about what only a bridge has (a ship's way under it).</summary>
    public static bool HasDeck(RoadCrossing? crossing) =>
        crossing != null && (crossing.Kind == CrossingKind.Bridge || (crossing.Kind == CrossingKind.Ford && crossing.Style == FordStyle.Span));

    /// <summary>The installed kits that fit a crossing that is not a viaduct, in their fixed order (<see cref="Installed"/>,
    /// <see cref="Fits"/>).</summary>
    public static IReadOnlyList<Kit> KitsThatFit(RoadCrossing crossing, WorldGenerator world, RoadRules rules) => KitsThatFit(crossing, world, Installed, rules);

    internal static IReadOnlyList<Kit> KitsThatFit(RoadCrossing crossing, WorldGenerator world, IReadOnlyList<Kit> installed, RoadRules rules)
    {
        var kits = new List<Kit>();
        foreach (Kit kit in installed)
            if (Fits(kit, crossing, world, rules)) kits.Add(kit);
        return kits;
    }

    /// <summary>Whether a kit can be laid over a crossing that is not a viaduct, as the network saved it: the Dvergr wood
    /// kit in the Mistlands; the railed kits anywhere else; the stone kit from the Black Forest on (every biome but the
    /// Meadows and the Mistlands) where it fits (<see cref="BridgeLayout.StoneFits"/>).</summary>
    public static bool Fits(Kit kit, RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        bool mistlands = InMistlands(crossing, world);
        return kit switch
        {
            Kit.DvergrWood => mistlands,
            Kit.WoodRail or Kit.WoodBraced => !mistlands,
            Kit.Stone => StoneBelongs(crossing, world) && BridgeLayout.StoneFits(crossing, world, rules),
            _ => false,
        };
    }

    /// <summary>Whether the stone kit belongs where a crossing stands, by its biome alone (<see cref="Fits"/>'s first part,
    /// before the kit's support estimate, <see cref="BridgeLayout.StoneFits"/>): outside the Mistlands, and stone over wood
    /// wherever at least the share stands outside the Meadows (a boundary leans to the stone). The search's height price asks
    /// it too (RoadPathfinder.BridgeHeightFactor), so a bridge is priced for a stone deck only where one may stand.</summary>
    public static bool StoneBelongs(RoadCrossing crossing, WorldGenerator world) =>
        !InMistlands(crossing, world) && LeansTo(crossing, world, StairKit.StoneOverWoodBelongs);

    /// <summary>Whether a crossing is a Mistlands one, as a staircase is (<see cref="StairKit.InMistlands"/>: at least
    /// <see cref="RoadBiome.Share"/> of it in the Mistlands), over its length from bank to bank (its pieces are chosen
    /// by the answer, so they cannot be what it counts). The one owner for the kit, the viaduct's refusal and the deck's width. The one owner of structure kit by biome (docs/OWNERS.md).</summary>
    public static bool InMistlands(RoadCrossing crossing, WorldGenerator world) => InMistlands(crossing.FromBank, crossing.ToBank, world);

    /// <summary><see cref="InMistlands(RoadCrossing, WorldGenerator)"/> of a crossing from <paramref name="fromBank"/> to
    /// <paramref name="toBank"/>: the banks are all it reads, so a valley probe asks it before it reads any ground
    /// (DvergrViaduct.ValleyCrossing).</summary>
    public static bool InMistlands(Vector2 fromBank, Vector2 toBank, WorldGenerator world) => LeansTo(fromBank, toBank, world, StairKit.MistlandsKitBelongs);

    /// <summary>Whether a crossing leans to the more advanced kit (<see cref="RoadBiome.Leans"/>) over its length from bank to bank.</summary>
    public static bool LeansTo(RoadCrossing crossing, WorldGenerator world, System.Func<Heightmap.Biome, bool> advanced) =>
        LeansTo(crossing.FromBank, crossing.ToBank, world, advanced);

    /// <summary><see cref="LeansTo(RoadCrossing, WorldGenerator, System.Func{Heightmap.Biome, bool})"/> from bank to bank.</summary>
    private static bool LeansTo(Vector2 fromBank, Vector2 toBank, WorldGenerator world, System.Func<Heightmap.Biome, bool> advanced) =>
        RoadBiome.LeansAlong(fromBank, toBank, world, advanced);

    /// <summary>
    /// The pieces of one crossing, in its kit (<see cref="KitFor"/>), none without one. The one place the pieces are chosen:
    /// the plan, the append queue and the counts all come through here.
    /// Every piece carries its crossing and the kit it was solved in (<see cref="StructurePiece.Kit"/>): the kit saved when
    /// the first is built (<see cref="ChooseKits"/>), whatever the kits that fit by then.
    /// The one owner of bridge and viaduct structure (docs/OWNERS.md).
    /// <para>A solve that laid a piece on finished ground not known (<see cref="StructureGround.FirstOnUnknownGround"/>: a
    /// location whose ground is not published, under a pier, a column or an end's stairs: a bug under the preload-list rule)
    /// lays nothing: its pieces are no verdict. Said as an error once (<see cref="StructureGround.NotLaid"/>), as a staircase
    /// is; nothing waits for it.</para>
    /// </summary>
    public static List<StructurePiece> Solve(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules) =>
        Solve(crossing, world, seed, StructureWear.Enabled(rules), rules);

    /// <inheritdoc cref="Solve(RoadCrossing, WorldGenerator, int)"/>
    internal static List<StructurePiece> Solve(RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, RoadRules rules) =>
        Solve(crossing, world, seed, weathered, rules, out _);

    /// <inheritdoc cref="Solve(RoadCrossing, WorldGenerator, int)"/>
    /// <param name="lack">What the bridge lacks, for a server's owner; null for a whole one, and for one refused with an error or a
    /// warning of its own (ground not known, not in the world).</param>
    private static List<StructurePiece> Solve(RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, RoadRules rules, out Lack? lack)
    {
        DevBuild.Count(ref s_solves);
        long started = DevBuild.TimedFrom;
        Kit? kit = KitFor(crossing, world, rules);
        lack = null;
        List<StructurePiece> pieces = SolveIn(kit, crossing, world, seed, weathered, rules, out DvergrViaduct.HoldReport? report);
        if (report != null && DvergrViaduct.Lacks(crossing, weathered, report) is var (line, missing)) lack = new Lack(line, missing);
        else if (kit == null && HasDeck(crossing))
            lack = new Lack(System.FormattableString.Invariant(
                $"[BRIDGES] bridge ({crossing.FromBank.x:F1}, {crossing.FromBank.y:F1}) -> ({crossing.ToBank.x:F1}, {crossing.ToBank.y:F1}) not built: no kind of bridge both fits there and holds up"), true);
        Func<int, int, float> vertex = StructureGround.Vertices(world, rules);
        // Ground not known under any piece: none is laid, said as an error (a kit lays no column, shaft or screen towards
        // NaN, so the solve itself finishes).
        if (pieces.Count > 0 && StructureGround.FirstOnUnknownGround(pieces, vertex) is StructurePiece on)
        {
            StructureGround.NotLaid(crossing, System.FormattableString.Invariant(
                $"[BRIDGES] {crossing.Kind} {kit} ({crossing.FromBank.x:F1}, {crossing.FromBank.y:F1}) -> ({crossing.ToBank.x:F1}, {crossing.ToBank.y:F1})"), on);
            pieces = new List<StructurePiece>();
            lack = null;
        }
        else
        {
            // Not in the world whole (StructureSites.SpatialFault over its pieces and the ground its record would hold, as
            // BuiltBridges.Keep measures it): one verdict for laying and saving, so none of it is laid, in any zone.
            if (pieces.Count > 0 && StructureSites.Refuses(crossing, "bridge", crossing.FromBank, crossing.ToBank, pieces, StructureGround.Measure(pieces, vertex)))
            {
                pieces = new List<StructurePiece>();
                lack = null;
            }
        }
        foreach (StructurePiece piece in pieces)
        {
            piece.Crossing = crossing;
            piece.Kit = kit;
            if (!weathered) piece.HealthFraction = 1f;
        }
        DevBuild.Solved(crossing, kit, started);
        return pieces;
    }

    /// <summary>The pieces <paramref name="kit"/> lays over <paramref name="crossing"/>, as they are (<see cref="Solve"/>'s one
    /// switch over the kits), none for no kit. Weathered (StructureWear, the Structures.Weathered setting): pieces missing and
    /// worn, as a ruin; else whole and at full health, the gap over a ship's way still open for boats.</summary>
    /// <param name="report">What the support rule changed of a viaduct; null for any other kit.</param>
    private static List<StructurePiece> SolveIn(Kit? kit, RoadCrossing crossing, WorldGenerator world, int seed, bool weathered, RoadRules rules,
        out DvergrViaduct.HoldReport? report)
    {
        report = null;
        return kit switch
        {
            Kit.DvergrViaduct => DvergrViaduct.Solve(crossing, world, seed, weathered, out report, rules),
            Kit.DvergrWood => weathered ? DvergrWoodBridge.Solve(crossing, world, seed, rules) : DvergrWoodBridge.SolveWhole(crossing, world, seed, rules),
            Kit.WoodRail => weathered ? BridgeLayout.SolveRailed(crossing, world, seed, BridgeLayout.Rail, rules)
                : BridgeLayout.SolveRailedWhole(crossing, world, seed, BridgeLayout.Rail, rules),
            Kit.WoodBraced => weathered ? BridgeLayout.SolveRailed(crossing, world, seed, BridgeLayout.Braced, rules)
                : BridgeLayout.SolveRailedWhole(crossing, world, seed, BridgeLayout.Braced, rules),
            Kit.Stone => weathered ? BridgeLayout.SolveStone(crossing, world, seed, rules) : BridgeLayout.SolveStoneComplete(crossing, world, seed, rules),
            _ => new List<StructurePiece>(),
        };
    }

    /// <summary>
    /// Every piece <paramref name="crossing"/> may be laid with, before its kit is chosen: its kit is chosen only as it is
    /// first built (<see cref="ChooseKit"/>), so the pieces of every kit it may be built in (its saved kit, a viaduct's, else
    /// each kit that fits, <see cref="KitsThatFit"/>), weathered and whole (<see cref="SolveIn"/>). None for a crossing with no
    /// deck. What the network asks of a crossing's structure before it keeps the road (RoadNetworkGenerator.InAnotherLocation).
    /// </summary>
    internal static IEnumerable<StructurePiece> EveryPieceItMayLay(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        foreach (var (_, _, pieces) in EveryLayItMay(crossing, world, rules))
            foreach (StructurePiece piece in pieces)
                yield return piece;
    }

    /// <summary><see cref="EveryPieceItMayLay"/> by the lay each piece is of: each kit it may be built in, weathered and whole, in
    /// that order, each solved as it is asked for. Its final check reads them all for its verdict and keeps the clips of the one
    /// its kit lays (RoadNetworkGenerator.InAnotherLocation, NetworkGround.ClipsLaid).</summary>
    internal static IEnumerable<(Kit kit, bool weathered, List<StructurePiece> pieces)> EveryLayItMay(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (!HasDeck(crossing)) yield break;
        IReadOnlyList<Kit> kits = Chosen(crossing.Kit) ? new[] { crossing.Kit!.Value }
            : IsViaduct(crossing, world, rules) ? new[] { Kit.DvergrViaduct } : KitsThatFit(crossing, world, rules);
        int seed = world.GetSeed();
        foreach (Kit kit in kits)
            foreach (bool weathered in new[] { true, false })
                yield return (kit, weathered, SolveIn(kit, crossing, world, seed, weathered, rules, out _));
    }

    private static int s_solves;

    /// <summary>How many sites <see cref="Solve"/> has solved this process.</summary>
    internal static int Solves => System.Threading.Volatile.Read(ref s_solves);

    /// <summary>The pieces of a crossing site as they are laid: those saved when its first zone was built
    /// (<see cref="BuiltBridges"/>, <see cref="StructureSites"/>), else solved now (<see cref="Solve"/>): a site nobody has reached, or one a world built
    /// zones of before sites were saved, which is laid zone by zone as it is solved.
    /// When the crossing is tracked by <see cref="BridgeJobRegistry"/>, applies the job's ruin (<see cref="ApplyJobRuin"/>),
    /// omits completed sites so player bridges are never overwritten, and lays the complete bridge for restored sites.</summary>
    public static List<StructurePiece> PiecesOf(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules)
    {
        BridgeJobRecord? job = BridgeJobRegistry.FindForCrossing(crossing);
        if (job != null)
        {
            if (job.Status == BridgeJobStatus.Completed)
                return new List<StructurePiece>();
            if (job.Status == BridgeJobStatus.Restored)
                return BuiltBridges.Of(crossing)?.PiecesFor(crossing) ?? RestoredPieces(crossing, world, seed, rules);
            List<StructurePiece> basePieces = BuiltBridges.Of(crossing)?.PiecesFor(crossing)
                ?? Solve(crossing, world, seed, weathered: true, rules);
            return ApplyJobRuin(basePieces, job);
        }
        return BuiltBridges.Of(crossing)?.PiecesFor(crossing) ?? Solve(crossing, world, seed, rules);
    }

    /// <summary>A restored bridge job's pieces as laid: the crossing's complete bridge (<see cref="SolveComplete"/>), each piece
    /// of the crossing, in its kit and whole. The one body of what a restored job lays: its plan, its site and its restoring.</summary>
    internal static List<StructurePiece> RestoredPieces(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules)
    {
        List<StructurePiece> complete = SolveComplete(crossing, world, seed, rules);
        Kit? kit = KitFor(crossing, world, rules);
        foreach (StructurePiece piece in complete)
        {
            piece.Crossing = crossing;
            piece.Kit = kit;
            piece.HealthFraction = 1f;
        }
        return complete;
    }

    /// <summary>Every piece a bridge job's crossing may have standing as Procedural Roads' own, whatever the job's status: its
    /// restored bridge (<see cref="RestoredPieces"/>) and its site as saved or solved weathered, of which its ruin
    /// (<see cref="ApplyJobRuin"/>) is a part. What a live piece is matched against to say it is the crossing's own.</summary>
    internal static List<StructurePiece> JobOwnedPieces(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules)
    {
        List<StructurePiece> all = RestoredPieces(crossing, world, seed, rules);
        all.AddRange(BuiltBridges.Of(crossing)?.PiecesFor(crossing) ?? Solve(crossing, world, seed, weathered: true, rules));
        return all;
    }

    /// <summary>
    /// Filters a crossing's solved pieces down to what its bridge job leaves standing:
    /// <list type="bullet">
    /// <item><see cref="BridgeJobStatus.Completed"/>: empty list (player's bridge stays untouched forever).</item>
    /// <item><see cref="BridgeJobStatus.Restored"/>: the pieces as solved.</item>
    /// <item>Open or claimed: the deck is gone. Omits all deck, railing, beam, stair and flair pieces; keeps grounded
    /// bank abutments/piers/footings (<see cref="StructurePieceKind.Post"/> without <see cref="StructurePiece.Railing"/>)
    /// and riverbed <see cref="StructurePieceKind.Debris"/> when <see cref="BridgeJobRecord.LeaveAbutments"/> is true,
    /// or returns empty when false.</item>
    /// </list>
    /// The one owner of laying a bridge job's ruin (docs/OWNERS.md).
    /// </summary>
    public static List<StructurePiece> ApplyJobRuin(IReadOnlyList<StructurePiece> pieces, BridgeJobRecord job)
    {
        if (job.Status == BridgeJobStatus.Completed)
            return new List<StructurePiece>();
        if (!job.IsUncompleted)
            return new List<StructurePiece>(pieces);
        if (!job.LeaveAbutments)
            return new List<StructurePiece>();

        var ruin = new List<StructurePiece>();
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece piece = pieces[i];
            bool keep = (piece.Kind == StructurePieceKind.Post && !piece.Railing)
                || piece.Kind == StructurePieceKind.Debris;
            if (!keep) continue;
            StructurePiece copy = BuiltSite.Copy(piece, piece.Crossing, piece.Kit);
            if (copy.HealthFraction > BridgeLayout.RuinHealthMax)
                copy.HealthFraction = BridgeLayout.RuinHealthMax;
            ruin.Add(copy);
        }
        return ruin;
    }

    /// <summary>
    /// The pieces of a crossing site whose first zone is built now: <paramref name="planned"/>, the site's pieces as the plan
    /// being laid solved them, else solved now (<see cref="Solve"/>), in the layout and kits of this build; saved with the
    /// ground they are laid on (<see cref="BuiltBridges.Keep"/>), so every later zone, on this build or a later one, lays the
    /// same pieces on the same ground. A site saved already keeps its pieces.
    /// </summary>
    public static List<StructurePiece> Build(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules, List<StructurePiece>? planned = null)
    {
        BridgeJobRecord? job = BridgeJobRegistry.FindForCrossing(crossing);
        if (job != null)
        {
            if (job.Status == BridgeJobStatus.Completed)
                return new List<StructurePiece>();
            if (job.IsUncompleted)
            {
                // Keep a job's ruin out of BuiltBridges so a later Restore or Reopen lays the whole bridge or the ruin.
                return ApplyJobRuin(planned ?? PlannedPieces(crossing, world, seed, rules), job);
            }
        }
        if (BuiltBridges.Of(crossing) is BuiltBridge built) return built.PiecesFor(crossing);
        List<StructurePiece> pieces = planned ?? PlannedPieces(crossing, world, seed, rules);
        if (pieces.Count > 0) BuiltBridges.Keep(crossing, pieces, StructureGround.Vertices(world, rules));
        return pieces;
    }

    /// <summary>The pieces of one crossing in its kit with nothing missing, the navigation gap filled in: what a player can
    /// repair it to (<see cref="Solve"/>'s plan, unruined), and what a restored bridge job lays.</summary>
    internal static List<StructurePiece> SolveComplete(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules) =>
        SolveCompleteIn(KitFor(crossing, world, rules), crossing, world, seed, rules);

    /// <summary>The repairable complete layout, shared by the support check, bridge job restoration, and the repair plan.</summary>
    private static List<StructurePiece> SolveCompleteIn(Kit? kit, RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules) => kit switch
    {
        Kit.DvergrViaduct => DvergrViaduct.SolveComplete(crossing, world, seed, rules),
        Kit.DvergrWood => DvergrWoodBridge.SolveComplete(crossing, world, seed, rules),
        Kit.WoodRail => BridgeLayout.SolveRailedComplete(crossing, world, seed, BridgeLayout.Rail, rules),
        Kit.WoodBraced => BridgeLayout.SolveRailedComplete(crossing, world, seed, BridgeLayout.Braced, rules),
        Kit.Stone => BridgeLayout.SolveStoneComplete(crossing, world, seed, rules),
        _ => new List<StructurePiece>(),
    };

    /// <summary>The deck's walking surface in the crossing's kit and kind (<see cref="Solve"/>'s choice): a viaduct's, else
    /// the wooden kits' (<see cref="BridgeLayout.WoodDeckHeight"/>: a ford span's footbridge, or the bridge's), which every
    /// other kit shares.</summary>
    public static float DeckHeight(RoadCrossing crossing, WorldGenerator world, RoadRules rules) =>
        IsViaduct(crossing, world, rules)
            ? DvergrViaduct.DeckHeight(crossing, world, rules) : BridgeLayout.WoodDeckHeight(crossing, world);

    /// <summary>Half the deck's width, the network's envelope every kit that fits lays its deck within, asked without
    /// choosing a kit: a viaduct's; in the Mistlands the Dvergr wood kit's (its planks are
    /// <see cref="DvergrWoodBridge.BeamLength"/> beams laid across the deck); else the railed and stone kits'.</summary>
    public static float DeckHalfWidth(RoadCrossing crossing, WorldGenerator world, RoadRules rules) =>
        IsViaduct(crossing, world, rules) ? DvergrViaduct.HalfWidth
        : world != null && Fits(Kit.DvergrWood, crossing, world, rules) ? DvergrWoodBridge.BeamLength * 0.5f
        : BridgeLayout.DeckHalfWidth;

    // ------------------------------------------- a walk under a structure

    /// <summary>A structure's piece a road under its deck keeps out of, as the deck's drawn model reads it before any solve
    /// (<see cref="UnderDeck"/>, StairKeepOut.ModelOf): its centre on the ground, half its length along the deck and half its
    /// width across, its underside under the deck surface (negative infinity: down to the ground). Each kit's owner says which
    /// (DvergrViaduct.PierKeepOut, BridgeLayout.StoneKeepOut).</summary>
    internal readonly record struct KeptOut(Vector2 Centre, float HalfAlong, float HalfAcross, float Underside);

    /// <summary>Whether a road point is under a deck, and whether it may pass there (<see cref="PassUnder"/>).</summary>
    internal enum Under { NotUnder, Under, Refused }

    /// <summary>
    /// A deck as a walk under it reads it (<see cref="UnderDeckOf(RoadCrossing, WorldGenerator?, RoadRules)"/>): its kit; its
    /// ends, surface and half width as every under-deck check reads them (<see cref="Ends"/>, <see cref="DeckHeight"/>,
    /// <see cref="DeckHalfWidth"/>); its floor's depth under the surface (<see cref="DeckDepth(Kit)"/>); the supports its kit's
    /// owner models (DvergrViaduct.PierKeepOut, BridgeLayout.StoneKeepOut); and its <see cref="Bodies"/>, what a walk under it
    /// keeps its player box out of (<see cref="PassUnder"/>).
    /// </summary>
    internal sealed class UnderDeck
    {
        public readonly Kit? Kit;
        public readonly StructureEnds.End Near, Far;
        public readonly float Deck, Half, Floor;
        public readonly Vector2 Dir, Side;
        public readonly KeptOut[] Supports;
        internal readonly float[]? ViaductPierAlongs;
        internal readonly Vector2 ViaductFromBank;
        /// <summary>Whether the cells off its ends stay closed to every road in the search (a valley viaduct's: its end stairs
        /// and aprons stand on the ground there, DvergrViaduct.MarkStanding).</summary>
        public readonly bool ClosedOffEnds;
        /// <summary>Whether its <see cref="Bodies"/> are its solved pieces (a deck laid or being built), else its drawn model.</summary>
        public readonly bool Solved;
        private readonly StairKeepOut? m_solved;
        private StairKeepOut? m_model;
        public UnderDeck(Kit? kit, StructureEnds.End near, StructureEnds.End far, float deck, float half, Vector2 dir, IEnumerable<KeptOut> supports,
            bool closedOffEnds, StairKeepOut? solved = null, bool isSolved = false, float[]? viaductPierAlongs = null, Vector2 viaductFromBank = default)
        {
            Kit = kit; Near = near; Far = far; Deck = deck; Half = half; Dir = dir; Side = new Vector2(-dir.y, dir.x);
            Floor = kit is Kit k ? DeckDepth(k) : 0f;
            Supports = supports as KeptOut[] ?? supports.ToArray();
            ViaductPierAlongs = viaductPierAlongs;
            ViaductFromBank = viaductFromBank;
            ClosedOffEnds = closedOffEnds;
            m_solved = solved;
            Solved = isSolved;
        }

        /// <summary>What stands over a walk under the deck, every kit with its supports: a deck laid or being built, its own
        /// deck's solved pieces (StairKeepOut.OfStructure, not whole: past its deck's edges the end meets its road); a deck the
        /// search prices before any solve, its drawn model (StairKeepOut.ModelOf: its slab down to its floor, and the supports
        /// its kit's owner models). Null for none.</summary>
        public StairKeepOut? Bodies => Solved ? m_solved : m_model ??= StairKeepOut.ModelOf(this);
    }

    /// <summary>The deck of <paramref name="crossing"/>, laid or being built, as a walk under it reads it: its kit
    /// (<see cref="KitFor"/>, the one owner) and its own deck's solved pieces (<see cref="UnderDeck.Bodies"/>). Null where the
    /// crossing has no deck that meets the road.</summary>
    internal static UnderDeck? UnderDeckOf(RoadCrossing crossing, WorldGenerator? world, RoadRules rules)
    {
        if (crossing == null || world == null || !HasDeck(crossing)) return null;
        return UnderDeckOf(crossing, world, IsViaduct(crossing, world, rules) ? Kit.DvergrViaduct : KitFor(crossing, world, rules), rules,
            StairKeepOut.OfStructure(crossing, world, whole: false, rules), solved: true);
    }

    /// <summary><see cref="UnderDeckOf(RoadCrossing, WorldGenerator?, RoadRules)"/> in <paramref name="kit"/> before any solve, its
    /// bodies its drawn model (a viaduct the road search's line would buy over a stored road, RoadPathfinder.RoadUnderLineClear; a
    /// short end's flight, StairKeepOut.DeckModel: the kit it is drawn in, <see cref="Drawn"/>).</summary>
    internal static UnderDeck? UnderDeckOf(RoadCrossing crossing, WorldGenerator? world, Kit? kit, RoadRules rules) =>
        crossing == null || world == null || !HasDeck(crossing) ? null : UnderDeckOf(crossing, world, kit, rules, null, solved: false);

    private static UnderDeck? UnderDeckOf(RoadCrossing crossing, WorldGenerator world, Kit? kit, RoadRules rules, StairKeepOut? bodies, bool solved)
    {
        var (near, far) = Ends(crossing, world, rules);
        if (!near.IsSet) return null;
        float[]? viaductPiers = null;
        IEnumerable<KeptOut> supports;
        if (kit == Kit.DvergrViaduct)
        {
            supports = System.Array.Empty<KeptOut>();
            if (!solved) viaductPiers = DvergrViaduct.PierAlongsArray(crossing, world, rules);
        }
        else if (kit == Kit.Stone)
        {
            supports = solved ? System.Array.Empty<KeptOut>() : BridgeLayout.StoneKeepOut(crossing, world);
        }
        else
        {
            supports = System.Array.Empty<KeptOut>();
        }
        return new UnderDeck(kit, near, far, DeckHeight(crossing, world, rules), DeckHalfWidth(crossing, world, rules), crossing.Direction, supports,
            closedOffEnds: kit == Kit.DvergrViaduct && crossing.ValleyJump, bodies, solved, viaductPiers, crossing.FromBank);
    }

    /// <summary>Flex shaved off the top of the player headroom box when passing
    /// under a structure (leaving 2.00 m clear above the road or walk, plenty for a 1.85 m player). Rock and vegetation clearing
    /// keep the full <see cref="RockClearances.Top"/>.</summary>
    internal const float PassUnderFlex = 0.1f;

    /// <summary>The top of a walk's pass-under headroom box over surface <paramref name="surface"/>:
    /// <see cref="RockClearances.Top"/> less <see cref="PassUnderFlex"/> (2.00 m clear above the road or walk). The one
    /// pass-under headroom top, shared by roads under decks (<see cref="PassUnder"/>), staircases over or under roads
    /// (RoadStairRuns.RoadHeadroomLowest / OverRoad / FlightUnderOf), staircases under structures (StairKeepOut), and a staircase
    /// over its own walk (StairLayout.OverItsOwnWalk / RowsPass).</summary>
    internal static float PassUnderTop(float surface) => RockClearances.Top(surface) - PassUnderFlex;

    /// <summary>The pass-under headroom top of a walking box (<see cref="WalkBox"/> or StairLayout.ClearanceOf, whose own
    /// stored top is <see cref="RockClearances.Top"/>): its top less <see cref="PassUnderFlex"/>.</summary>
    internal static float PassUnderTop(in StairClearance walk) => walk.Centre.y + walk.Half.y - PassUnderFlex;

    /// <summary>
    /// The one pass-under rule (with its 0.10 m top flex), for roads and staircases
    /// alike: may a walk at <paramref name="p"/>, its surface at <paramref name="h"/> and <paramref name="w"/> wide, pass under
    /// the deck <paramref name="d"/>? Its player box (<see cref="WalkBox"/>: RockClearances.Bottom over its surface up to
    /// <see cref="PassUnderTop(float)"/>, 2.00 m clear) meets no body of what stands over it (<see cref="UnderDeck.Bodies"/>:
    /// the deck, its supports, cornices and arches, every kit). Asked by the search (RoadPathfinder's step cost, a road or a
    /// staircase's step under a laid deck; RoadPathfinder.RoadUnderLineClear, a viaduct over a stored road) and the build
    /// (RoadNetworkGenerator.BuiltRefusal, a road's own deck over road; RoadNetworkGenerator.UnderALaidDeck, a road under a laid
    /// deck) alike; a staircase's walking boxes meet the same bodies (StairKeepOut.DeckModel, OfStructure).
    /// <list type="bullet">
    /// <item><see cref="Under.NotUnder"/>: not under the deck (StructureEnds.UnderTheDeck, the one test of that);</item>
    /// <item><see cref="Under.Refused"/>: its player box meets one of the deck's bodies;</item>
    /// <item><see cref="Under.Under"/>: it passes, at RoadRules.ViaductUnderPriceShare of its price in the search.</item>
    /// </list>
    /// </summary>
    internal static Under PassUnder(Vector2 p, float h, float w, UnderDeck d, out string? why)
    {
        why = null;
        if (!StructureEnds.UnderTheDeck(p, h, w, d.Near, d.Far, d.Deck, d.Half)) return Under.NotUnder;
        if (d.Bodies?.MetAt(WalkBox(p, h, w, d.Dir), out StructurePieceKind kind) is Vector2 at)
        {
            why = FormattableString.Invariant($"{d.Deck - h:F1} m below it, its {Said(kind)} at ({at.x:F1}, {at.y:F1}) in a player's headroom");
            return Under.Refused;
        }
        return Under.Under;
    }

    /// <summary>A road's walking box at <paramref name="p"/> (<paramref name="w"/> across and along, square to <paramref name="dir"/>):
    /// from RockClearances.Bottom over its surface <paramref name="h"/> to RockClearances.Top, matching StairLayout.ClearanceOf;
    /// pass-under checks (StairKeepOut.MetAt) read its top through <see cref="PassUnderTop(in StairClearance)"/>.</summary>
    internal static StairClearance WalkBox(Vector2 p, float h, float w, Vector2 dir)
    {
        float bottom = RockClearances.Bottom(h), top = RockClearances.Top(h);
        return new StairClearance(new Vector3(p.x, (bottom + top) * 0.5f, p.y), new Vector3(w * 0.5f, (top - bottom) * 0.5f, w * 0.5f),
            StairLayout.Bearing(new Vector2(0f, 0f), dir), h);
    }

    /// <summary>A body's kind in a refusal's words: a support (a pier, a column, a post) or the deck.</summary>
    private static string Said(StructurePieceKind kind) =>
        kind is StructurePieceKind.ViaductDeck or StructurePieceKind.Deck or StructurePieceKind.Beam ? "deck" : "support";

    /// <summary>Whether <paramref name="p"/> lies off the ends of the deck <paramref name="d"/> along its line (before its near
    /// edge or past its far edge, as StructureEnds.UnderTheDeck measures them).</summary>
    internal static bool OffTheEnds(Vector2 p, UnderDeck d)
    {
        Vector2 line = d.Far.Edge - d.Near.Edge;
        float length = line.magnitude;
        if (length < 1e-3f) return true;
        float along = Vector2.Dot(p - d.Near.Edge, line * (1f / length));
        return along <= 0.25f || along >= length - 0.25f;
    }

    /// <summary>Both ends of a crossing structure as they meet the road, near (from-bank) end first: the one owner's
    /// (<see cref="StructureEnds.Of"/>), the same for every kit. Unset (default) for a waded or raised ford, which is road.</summary>
    public static (StructureEnds.End near, StructureEnds.End far) Ends(RoadCrossing crossing, WorldGenerator world, RoadRules rules) => StructureEnds.Of(crossing, world, rules);

    /// <summary>The kits of the bridges these pieces belong to saved, as they are built: the kit the pieces were solved in
    /// (<see cref="StructurePiece.Kit"/>), so the bridge stands in the kit it is built in even where the kits that fit have
    /// changed since its plan was solved; a piece that carries none has its crossing's kit chosen now
    /// (<see cref="ChooseKit"/>). Whether any was saved now.</summary>
    public static bool ChooseKits(IEnumerable<StructurePiece> pieces, WorldGenerator world, IEnumerable<RoadCrossing> network, RoadRules rules)
    {
        bool chosen = false;
        RoadCrossing? last = null;
        foreach (StructurePiece piece in pieces)
        {
            if (piece.Crossing == null || piece.Crossing == last) continue;
            last = piece.Crossing;
            chosen |= piece.Kit is Kit planned ? KeepKit(piece.Crossing, planned, network, built: true) : ChooseKit(piece.Crossing, world, network, rules);
        }
        return chosen;
    }

    /// <summary>None: a bridge keeps vegetation off its walking surface (<see cref="AddWalks"/>), not off squares round its
    /// pieces; a bridge job's span is kept clear zone by zone (<see cref="AddJobClearAreas"/>).</summary>
    public void AddClearAreas(List<StructurePiece> zonePieces, List<(Vector3 centre, float radius)> areas) { }

    /// <summary>
    /// Adds the clear areas of every open or claimed bridge job reaching into <paramref name="zone"/>, including jobs with
    /// <see cref="BridgeJobRecord.LeaveAbutments"/> false or mid-span zones that carry no abutment pieces: each area along the
    /// span whose circle reaches the zone, once. The one emitter of a bridge job's clear areas.
    /// </summary>
    internal static void AddJobClearAreas(Vector2s zone, List<(Vector3 centre, float radius)> areas)
    {
        if (!BridgeJobRegistry.HasUncompletedJobs || NetworkCutoff.Excludes(zone)) return;
        List<BridgeJobRecord> active = BridgeJobRegistry.UncompletedSnapshot();
        Vector3 zoneCentre = ZoneSystem.GetZonePos(zone);
        for (int i = 0; i < active.Count; i++)
        {
            BridgeJobRecord job = active[i];
            BridgeJobEvaluator.CrossingFrame frame = BridgeJobEvaluator.CrossingFrame.Of(job.FromBank2D, job.ToBank2D);
            if (!frame.Valid) continue;
            float clearRadius = BridgeJobEvaluator.JobClearRadius;
            float reach = RoadConstants.HalfZoneSize + clearRadius;
            int steps = Math.Max(1, Mathf.CeilToInt(frame.Span / BridgeLayout.DeckSpan));
            for (int k = 0; k <= steps; k++)
            {
                Vector2 p = frame.At(frame.Span * k / steps, 0f);
                if (FloatBits.Abs(p.x - zoneCentre.x) > reach || FloatBits.Abs(p.y - zoneCentre.z) > reach) continue;
                areas.Add((new Vector3(p.x, job.DeckHeight, p.y), clearRadius));
            }
        }
    }

    /// <summary>The walking surface of these laid pieces (<see cref="WalkOf"/>), each piece's own, so neither their order nor
    /// a piece beside them changes another's.</summary>
    public void AddWalks(List<StructurePiece> pieces, List<StairSupport.Walk> walks) => Walked(pieces, (_, walk) => walks.Add(walk), RoadRules.OfNetwork);

    /// <summary>The walks of the buildable bridges' pieces in each near zone (<see cref="AddWalks"/>), zone by zone, plus the
    /// open/claimed bridge job build-envelope corridors so vegetation stays clear across withheld spans.</summary>
    public void AddWalksNear(IReadOnlyList<Vector2s> near, System.Func<Vector2s, List<StructurePiece>?> buildable, List<StairSupport.Walk> walks)
    {
        foreach (Vector2s zone in near)
            if (buildable(zone) is { } pieces) AddWalks(pieces, walks);
        if (!BridgeJobRegistry.HasUncompletedJobs) return;
        var nearSet = new HashSet<Vector2s>(near);
        foreach (BridgeJobRecord job in BridgeJobRegistry.UncompletedSnapshot())
        {
            Vector2s[] jobZones = BridgeJobRegistry.GetCorridorZones(job);
            bool touches = false, excluded = false;
            foreach (Vector2s z in jobZones)
            {
                if (NetworkCutoff.Excludes(z)) { excluded = true; break; }
                touches |= nearSet.Contains(z);
            }
            if (!touches || excluded) continue;
            if (JobCorridorWalk(job) is StairSupport.Walk corridorWalk)
                walks.Add(corridorWalk);
        }
    }

    /// <summary>A bridge job's span as one walk, bank to bank along the crossing's frame (<see cref="BridgeJobEvaluator.CrossingFrame"/>),
    /// a deck's width across and depth under its deck height.</summary>
    private static StairSupport.Walk? JobCorridorWalk(BridgeJobRecord job)
    {
        BridgeJobEvaluator.CrossingFrame frame = BridgeJobEvaluator.CrossingFrame.Of(job.FromBank2D, job.ToBank2D);
        if (!frame.Valid) return null;
        float heading = StairLayout.Bearing(job.FromBank2D, job.ToBank2D);
        float deckDepth = BridgeLayout.DeckDepth;
        return new StairSupport.Walk(job.FromBank2D, heading, frame.Span, BridgeLayout.DeckHalfWidth * 2f,
            job.DeckHeight - deckDepth, false, deckDepth);
    }

    /// <summary>Each walked piece of <paramref name="pieces"/> with its walk (<see cref="WalkOf"/>), a viaduct's deck read at its
    /// walking surface (DvergrViaduct.DeckHeight).</summary>
    private static void Walked(List<StructurePiece> pieces, System.Action<StructurePiece, StairSupport.Walk> walked, RoadRules rules)
    {
        WorldGenerator? world = WorldGenerator.instance;
        RoadCrossing? viaduct = null;
        float deck = float.NaN;
        foreach (StructurePiece piece in pieces)
        {
            if (piece.Kind == StructurePieceKind.ViaductDeck && piece.Crossing != viaduct)
            {
                viaduct = piece.Crossing;
                deck = viaduct != null && world != null ? DvergrViaduct.DeckHeight(viaduct, world, rules) : float.NaN;
            }
            if (WalkOf(piece, deck) is StairSupport.Walk walk) walked(piece, walk);
        }
    }

    /// <summary>
    /// The walking surface of one laid bridge piece as its footprint (<see cref="StairSupport.Walk"/>), null for a piece nobody
    /// walks on. Walked: every kit's deck (<see cref="StructurePieceKind.Deck"/>: the railed kits' floors, the stone kit's
    /// floors and strips, the Dvergr wood kit's planks), the viaduct's course and its iron walk (<see cref="DvergrViaduct.Walked"/>,
    /// <paramref name="viaductDeck"/> its walking surface). Never a post, beam, pier, parapet, arch, debris or
    /// flair, nor the viaduct's floors under its course, nor a step: an end's steps are its deck flight's, a staircase
    /// (StructureEnds.ShortFlight), whose walk is the staircase's (docs/OWNERS.md, Jobs: is this piece walked on,
    /// <see cref="StructurePiece.Walked"/>; StairStructures.AddWalks, StairStructures.AddClearances). A deck piece's footprint is
    /// its prefab's measured bounds (<see cref="BuriedPieces.BoundsOf"/>, the Dvergr plank's too) turned by its yaw:
    /// its underside their bottom, its walking surface their top. The one producer of a bridge's deck walk: its vegetation
    /// (<see cref="AddWalks"/>) and its rock (<see cref="AddClearances"/>) read it.
    /// </summary>
    internal static StairSupport.Walk? WalkOf(StructurePiece piece, float viaductDeck)
    {
        switch (piece.Kind)
        {
            case StructurePieceKind.Deck:
            case StructurePieceKind.ViaductDeck when DvergrViaduct.Walked(piece, viaductDeck):
                return BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max) ? DeckWalk(piece, min, max) : null;
            default:
                return null;
        }
    }

    /// <summary>A level deck piece's footprint from its bounds about its origin (<paramref name="min"/>, <paramref name="max"/>),
    /// turned by its yaw: its local z along the walk's heading, its local x across.</summary>
    private static StairSupport.Walk DeckWalk(StructurePiece piece, Vector3 min, Vector3 max)
    {
        float heading = piece.YawDegrees;
        Vector2 back = new Vector2(piece.Position.x, piece.Position.z) + StairLayout.Right(heading) * ((min.x + max.x) / 2f)
            + StairLayout.Forward(heading) * min.z;
        return new StairSupport.Walk(back, heading, max.z - min.z, max.x - min.x, piece.Position.y + min.y, false, max.y - min.y);
    }

    /// <summary>
    /// The rock a walker on a bridge needs cleared, within reach of a point: a box over every walked piece
    /// (<see cref="WalkOf"/>) of the buildable bridges near it (StructurePlans.BuildableNear), its footprint as laid, from the
    /// bottom of the deck in its kit (its walking surface less <see cref="DeckDepth(Kit)"/>)
    /// to a walker's headroom over its highest walk (<see cref="RockClearances.Top"/>). A rock there goes whole
    /// (<see cref="StructureClearance.WholeOnly"/>: a deck's clearance takes it, RoadRockPolicy.DeckTakes). Nothing for a
    /// rail, parapet, arch or support: only the deck's walk (an end's steps are its deck flight's, a staircase's, cleared by
    /// StairStructures.AddClearances). The one owner of which rocks a road clears or carves for a deck (docs/OWNERS.md).
    /// </summary>
    public void AddClearances(Vector3 centre, float radius, List<StructureClearance> clearances)
    {
        var c = new Vector2(centre.x, centre.z);
        Walked(StructurePlans.BuildableNear(this, centre, radius + LongestPiece), (piece, walk) =>
        {
            float highest = walk.Walking(walk.Depth), top = RockClearances.Top(highest);
            float bottom = highest - DeckDepth(piece.Kit ?? Kit.Undecided);
            Vector2 middle = walk.At(walk.Depth / 2f, 0f);
            var half = new Vector3(walk.Across / 2f, (top - bottom) / 2f, walk.Depth / 2f);
            if (Vector2.Distance(middle, c) > radius + new Vector2(half.x, half.z).magnitude) return;
            clearances.Add(new StructureClearance(new Vector3(middle.x, (bottom + top) / 2f, middle.y), half, walk.Heading, highest,
                wholeOnly: true, keepsLocationRocks: false));
        }, RoadRules.OfNetwork);
        if (!BridgeJobRegistry.HasUncompletedJobs) return;
        foreach (BridgeJobRecord job in BridgeJobRegistry.UncompletedSnapshot())
        {
            if (JobCorridorWalk(job) is not StairSupport.Walk walk) continue;
            float highest = job.DeckHeight;
            float top = RockClearances.Top(highest);
            float bottom = highest - BridgeLayout.DeckDepth;
            Vector2 middle = walk.At(walk.Depth / 2f, 0f);
            var half = new Vector3(walk.Across / 2f, (top - bottom) / 2f, walk.Depth / 2f);
            if (Vector2.Distance(middle, c) > radius + new Vector2(half.x, half.z).magnitude) continue;
            clearances.Add(new StructureClearance(new Vector3(middle.x, (bottom + top) / 2f, middle.y), half, walk.Heading, highest,
                wholeOnly: true, keepsLocationRocks: false));
        }
    }

    /// <summary>The longest walked piece of any kit, the Dvergr plank: how far past a probe's reach a piece's origin may stand
    /// and its walk still reach in.</summary>
    private static float LongestPiece => DvergrWoodBridge.BeamLength;
}
