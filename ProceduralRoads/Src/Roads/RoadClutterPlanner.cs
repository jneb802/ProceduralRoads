using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Deterministic, zone-boundary-stable candidate generator, hard safety/exclusion verifier, and conflict resolver
/// for RoadClutter (docs/OWNERS.md).
/// Pure logic: never reads UnityEngine.Random, never alters road/stair/crossing geometry, and applies static checks
/// before ranking so live vetoes never promote a neighbour based on zone load order.
/// </summary>
public static class RoadClutterPlanner
{
    /// <summary>Extra clearance added outside the road's half-width to protect the full travel corridor (0.25 m each side = 4.5 m clear cart lane).</summary>
    public const float CorridorSafetyMarginMeters = 0.25f;

    /// <summary>Minimum vertical headroom above the highest road surface point for over-road arches.</summary>
    public const float MinArchHeadroomMeters = 4.0f;

    /// <summary>Maximum heading change over 12 m along a road section for an over-road arch site.</summary>
    public const float MaxArchHeadingChangeDegrees = 10f;

    /// <summary>Minimum distance from crossings, staircases, and forks for an over-road arch site.</summary>
    public const float MinArchStructureClearanceMeters = 20f;

    /// <summary>Maximum rigid group tilt angle around the base anchor pivot (degrees).</summary>
    public const float MaxGroupTiltDegrees = 20f;

    /// <summary>Maximum piece count per clutter rule.</summary>
    internal const int MaxPiecesPerRule = 36;

    /// <summary>Sample stride along canonical road sections for candidate slot generation (metres).</summary>
    public const float SectionSlotStrideMeters = 16f;

    /// <summary>The band round a zone (metres) whose slots its local pass evaluates: a road this close can place a group the
    /// zone owns, and the candidates its neighbours own there compete in its plan.</summary>
    internal const float LocalBandMeters = 16f;

    /// <summary>Maximum grade qualifying a stretch as a gentle rest landing pull-off.</summary>
    public const float RestLandingMaxGrade = 0.05f;

    /// <summary>
    /// Outward offset (metres) applied along each plank's text-facing normal for <see cref="ClutterPieceSpec.DoubleSided"/>
    /// sign arms so both planks sit cleanly proud of a 0.20 m half-width timber post/beam (<c>wood_pole</c>/<c>wood_pole2</c>
    /// span -0.20..+0.20 m; sign half-thickness = 0.0445 m -> inner face at 0.1755 m for solid WearNTear contact with the
    /// 0.20 m post, outer text face at 0.2645 m cleanly proud of the post with zero clipping).
    /// </summary>
    public const float DoubleSidedSignHalfOffset = 0.22f;

    /// <summary>Half-size of a Valheim zone (32 m) minus a safety margin, so a group and its footprint stay inside one zone.</summary>
    private const float ZoneHalfInterior = RoadConstants.HalfZoneSize - 0.25f;

    /// <summary>Context supplying world terrain, biome, structures, and exclusions to <see cref="PlanZone"/>.</summary>
    public sealed class PlanContext
    {
        public int WorldSeed { get; init; }
        public RoadRules Rules { get; init; } = RoadRules.Default;
        public RoadClutterConfig Config { get; init; } = RoadClutterConfig.Default;
        public RoadClutterIndex Index { get; init; } = null!;
        public IReadOnlyList<ClutterRuleSpec> ActiveRules { get; init; } = Array.Empty<ClutterRuleSpec>();
        public IReadOnlyList<RoadCrossing> Crossings { get; init; } = Array.Empty<RoadCrossing>();
        public IReadOnlyList<StairRun> Staircases { get; init; } = Array.Empty<StairRun>();
        /// <summary>The active groups the world holds, keyed by <c>PackGuid:RuleId</c>, for <see cref="ClutterRuleSpec.MaxPerWorld"/>.</summary>
        public IReadOnlyDictionary<string, int>? WorldRuleCounts { get; init; }
        /// <summary>The bids this plan reads (<see cref="BidBook"/>); one is made for the plan where none is given or it answers
        /// for another index, seed, configuration or rule set.</summary>
        public BidBook? Bids { get; set; }
        /// <summary>Interpolated finished ground sampler (x, z) -> y (NaN if unknown).</summary>
        public Func<float, float, float> FinishedGroundAt { get; init; } = (_, _) => float.NaN;
        /// <summary>The world's own ground (x, z) -> y, a bid's fit is judged on (<see cref="BidBook"/>): the same wherever the
        /// bid is asked from, and cheap far from the zone planned. <see cref="FinishedGroundAt"/> where none is given.</summary>
        public Func<float, float, float>? WorldGroundAt { get; init; }
        /// <summary>Biome sampler (x, z) -> biome (always backed by <see cref="RoadBiome.At(WorldGenerator, Vector2)"/>).</summary>
        public Func<float, float, Heightmap.Biome> BiomeAt { get; init; } = (_, _) => Heightmap.Biome.None;
        /// <summary>Optional location-footprint block test (worldXZ, radius) -> true if inside any protected location footprint.</summary>
        public Func<Vector2, float, bool> OverlapsLocation { get; init; } = (_, _) => false;
        /// <summary>Optional spatial stair-piece query backed by <see cref="StairStructures.PiecesNear"/>.</summary>
        public Func<Vector2, float, bool>? HasNearbyStairPiece { get; init; }
        /// <summary>Optional planned-structure piece query backed by <see cref="StructurePlans.PlanFor"/> (piers, abutments, ramps).</summary>
        public Func<Vector2, float, bool>? HasNearbyStructurePiece { get; init; }
    }

    internal readonly struct CandidateSlot
    {
        public readonly ClutterSlotType SlotType;
        public readonly Vector3 RoadCenter;
        public readonly Vector2 Tangent;
        public readonly float Grade;
        public readonly ulong SectionHash;
        public readonly int DistDm;
        public readonly RoadClutterIndex.ForkCluster? Fork;
        public readonly string BridgeJobId;
        public readonly RoadClutterIndex.RoadSection? Section;
        public readonly float SectionDist;

        public CandidateSlot(
            ClutterSlotType slotType,
            Vector3 roadCenter,
            Vector2 tangent,
            float grade,
            ulong sectionHash,
            int distDm,
            RoadClutterIndex.ForkCluster? fork = null,
            string bridgeJobId = "",
            RoadClutterIndex.RoadSection? section = null,
            float sectionDist = 0f)
        {
            SlotType = slotType;
            RoadCenter = roadCenter;
            Tangent = tangent;
            Grade = grade;
            SectionHash = sectionHash;
            DistDm = distDm;
            Fork = fork;
            BridgeJobId = bridgeJobId ?? "";
            Section = section;
            SectionDist = sectionDist;
        }
    }

    /// <summary>
    /// Fast check whether any indexed road section, fork, or threshold comes close enough to <paramref name="targetZone"/>
    /// to ever place a clutter group owned by <paramref name="targetZone"/>. Allows roadless zones to exit in O(1)
    /// without building terrain samplers or expanding the cross-zone conflict halo.
    /// </summary>
    internal static bool ZoneHasNearbyRoad(Vector2s targetZone, RoadClutterIndex index)
    {
        if (index == null) return false;
        Vector3 zc = ZoneSystem.GetZonePos(targetZone);
        const float margin = LocalBandMeters;
        float minX = zc.x - RoadConstants.HalfZoneSize - margin;
        float maxX = zc.x + RoadConstants.HalfZoneSize + margin;
        float minZ = zc.z - RoadConstants.HalfZoneSize - margin;
        float maxZ = zc.z + RoadConstants.HalfZoneSize + margin;

        List<RoadClutterIndex.RoadSection> localSections = index.GetSectionsNearZone(targetZone, 1);
        for (int i = 0; i < localSections.Count; i++)
        {
            RoadClutterIndex.RoadSection s = localSections[i];
            if (s.Manual) continue;
            if (s.MaxX >= minX && s.MinX <= maxX && s.MaxZ >= minZ && s.MinZ <= maxZ)
                return true;
        }
        List<RoadClutterIndex.ForkCluster> localForks = index.GetForksNearZone(targetZone, 1);
        for (int i = 0; i < localForks.Count; i++)
        {
            Vector3 c = localForks[i].Center;
            if (c.x >= minX && c.x <= maxX && c.z >= minZ && c.z <= maxZ)
                return true;
        }
        List<RoadClutterIndex.ThresholdAnchor> localThresholds = index.GetThresholdsNearZone(targetZone, 1);
        for (int i = 0; i < localThresholds.Count; i++)
        {
            Vector3 c = localThresholds[i].Position;
            if (c.x >= minX && c.x <= maxX && c.z >= minZ && c.z <= maxZ)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Computes the clutter groups owned by <paramref name="targetZone"/> (docs/OWNERS.md). Every slot beside the generated
    /// network bids once per tier (<see cref="BidBook"/>): the rule its hash draws there, ranked by <c>(Priority desc, hash asc)</c>.
    /// A bid wins only where it fits on the world's own ground and no higher-ranked bid of its tier that fits lies within the
    /// spacing the two keep (<see cref="SpacingBetween"/>), whether or not that one wins; a cadence bid also yields to the winning
    /// rare bids (<see cref="BidBook.Wins"/>). So what a zone places is the same whichever zones were planned before it. A winning
    /// bid the zone owns is then built on the finished ground: its ground, shoulder and hard exclusions, falling back to another rule of its tier where the drawn one does
    /// not fit. Of two built groups whose footprints meet (both the zone's: a footprint stays inside its zone), the higher-ranked
    /// stands. <see cref="ClutterRuleSpec.MaxPerWorld"/> alone is counted against the groups the world holds when the zone is
    /// planned (<see cref="PlanContext.WorldRuleCounts"/>), so a capped rule's groups go to the zones planned first.
    /// </summary>
    public static List<ClutterGroupPlan> PlanZone(Vector2s targetZone, PlanContext ctx)
    {
        var owned = new List<ClutterGroupPlan>();
        if (ctx == null || ctx.Index == null || !ctx.Config.IsActive || ctx.ActiveRules.Count == 0)
            return owned;

        // A zone no generated road, fork or threshold comes within LocalBandMeters of can own no group.
        if (!ZoneHasNearbyRoad(targetZone, ctx.Index))
            return owned;

        BidBook book = ctx.Bids != null && ctx.Bids.Matches(ctx) ? ctx.Bids : new BidBook(ctx);
        Vector3 centre = ZoneSystem.GetZonePos(targetZone);
        float band = RoadConstants.HalfZoneSize + LocalBandMeters;
        var built = new List<(Bid bid, ClutterGroupPlan group)>();
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                List<Bid> bids = book.In(new Vector2s(targetZone.x + dx, targetZone.y + dz));
                for (int i = 0; i < bids.Count; i++)
                {
                    Bid bid = bids[i];
                    if (Mathf.Abs(bid.At.x - centre.x) > band || Mathf.Abs(bid.At.y - centre.z) > band) continue;
                    if (!book.Wins(bid)) continue;
                    ClutterGroupPlan? g = book.Built(bid, ctx);
                    if (g != null && g.OwnerZone == targetZone) built.Add((bid, g));
                }
            }
        built.Sort((a, b) => CompareRank(a.bid, b.bid));

        Dictionary<string, int>? counts = null;
        for (int i = 0; i < built.Count; i++)
        {
            ClutterGroupPlan g = built[i].group;
            bool meets = false;
            for (int k = 0; k < i && !meets; k++)
                meets = FootprintsMeet(g, built[k].group);
            if (meets) continue;
            if (g.MaxPerWorld > 0)
            {
                counts ??= new Dictionary<string, int>(StringComparer.Ordinal);
                string rk = $"{g.PackGuid}:{g.RuleId}";
                if (!counts.TryGetValue(rk, out int held) && ctx.WorldRuleCounts != null)
                    ctx.WorldRuleCounts.TryGetValue(rk, out held);
                if (held >= g.MaxPerWorld) continue;
                counts[rk] = held + 1;
            }
            owned.Add(g);
        }
        return owned;
    }

    /// <summary>A slot's bid for one tier: the rule its hash draws there, and its rank (<see cref="CompareRank"/>).</summary>
    internal readonly struct Bid
    {
        public readonly CandidateSlot Slot;
        public readonly ClutterRarity Tier;
        public readonly ClutterRuleSpec Rule;
        public readonly ulong Hash;

        public Bid(CandidateSlot slot, ClutterRarity tier, ClutterRuleSpec rule, ulong hash)
        {
            Slot = slot;
            Tier = tier;
            Rule = rule;
            Hash = hash;
        }

        public Vector2 At => new(Slot.RoadCenter.x, Slot.RoadCenter.z);
        public (ulong, int, ClutterSlotType, ClutterRarity) Key => (Slot.SectionHash, Slot.DistDm, Slot.SlotType, Tier);
    }

    /// <summary>
    /// The bids of one index, world seed, configuration and rule set, read zone by zone as plans ask for them and kept
    /// (docs/OWNERS.md): a section's slots are read once, a bid's win judged once, a winning bid built once. What the book
    /// holds changes only what a plan costs; every answer is the same function of the index, seed, rules and ground.
    /// </summary>
    public sealed class BidBook
    {
        private readonly RoadClutterIndex _index;
        private readonly int _seed;
        private readonly RoadClutterConfig _config;
        private readonly IReadOnlyList<ClutterRuleSpec> _rules;
        private readonly PlanContext _ctx;
        /// <summary><see cref="_ctx"/> on the world's own ground (<see cref="PlanContext.WorldGroundAt"/>).</summary>
        private readonly PlanContext _fitCtx;
        private readonly Dictionary<(ulong, int, ClutterSlotType, ClutterRarity), bool> _fits = new();
        private readonly Dictionary<Vector2s, List<Bid>> _byZone = new();
        private readonly HashSet<int> _sectionsRead = new();
        private readonly HashSet<Vector2s> _zonesRead = new();
        private readonly Dictionary<(ulong, int, ClutterSlotType, ClutterRarity), bool> _wins = new();
        private readonly Dictionary<(ulong, int, ClutterSlotType, ClutterRarity), ClutterGroupPlan?> _built = new();
        private readonly Dictionary<ClutterRuleSpec, float> _reach = new();
        private static readonly List<Bid> None = new();

        public BidBook(PlanContext ctx)
        {
            _index = ctx.Index;
            _seed = ctx.WorldSeed;
            _config = ctx.Config;
            _rules = ctx.ActiveRules;
            _ctx = ctx;
            _fitCtx = ctx.WorldGroundAt == null ? ctx : new PlanContext
            {
                WorldSeed = ctx.WorldSeed, Rules = ctx.Rules, Config = ctx.Config, Index = ctx.Index, ActiveRules = ctx.ActiveRules,
                Crossings = ctx.Crossings, Staircases = ctx.Staircases, FinishedGroundAt = ctx.WorldGroundAt, BiomeAt = ctx.BiomeAt,
                OverlapsLocation = ctx.OverlapsLocation, HasNearbyStairPiece = ctx.HasNearbyStairPiece,
                HasNearbyStructurePiece = ctx.HasNearbyStructurePiece,
            };
            for (int i = 0; i < _rules.Count; i++)
            {
                float reach = 0f;
                for (int k = 0; k < _rules.Count; k++)
                {
                    bool roadside = _rules[i].SupportsSlot(ClutterSlotType.Roadside) && _rules[k].SupportsSlot(ClutterSlotType.Roadside);
                    float d = SpacingBetween(_rules[i], _rules[k], roadside, _config);
                    if (d > reach) reach = d;
                }
                _reach[_rules[i]] = reach;
            }
        }

        /// <summary>Whether this book answers for <paramref name="ctx"/>: the same index, seed, configuration and rules.</summary>
        public bool Matches(PlanContext ctx) =>
            ReferenceEquals(ctx.Index, _index) && ctx.WorldSeed == _seed && ctx.Config == _config && ReferenceEquals(ctx.ActiveRules, _rules);

        /// <summary>The bids whose slot lies in <paramref name="zone"/>.</summary>
        internal List<Bid> In(Vector2s zone)
        {
            if (_zonesRead.Add(zone))
            {
                IReadOnlyList<RoadClutterIndex.RoadSection> sections = _index.SectionsInZone(zone);
                var unread = new List<RoadClutterIndex.RoadSection>();
                for (int i = 0; i < sections.Count; i++)
                    if (_sectionsRead.Add(sections[i].Id)) unread.Add(sections[i]);
                Add(ExtractCandidateSlots(unread, new List<RoadClutterIndex.ForkCluster>(), new List<RoadClutterIndex.ThresholdAnchor>(), _ctx));
                Add(ExtractCandidateSlots(new List<RoadClutterIndex.RoadSection>(), _index.GetForksNearZone(zone, 0),
                    _index.GetThresholdsNearZone(zone, 0), _ctx));
            }
            return _byZone.TryGetValue(zone, out List<Bid>? bids) ? bids : None;
        }

        private void Add(List<CandidateSlot> slots)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                CandidateSlot slot = slots[i];
                Heightmap.Biome biome = _ctx.BiomeAt(slot.RoadCenter.x, slot.RoadCenter.z);
                Vector2s zone = ZoneSystem.GetZone(slot.RoadCenter);
                foreach (ClutterRarity tier in Tiers)
                {
                    if (!TryBid(slot, biome, tier, _ctx, out Bid bid)) continue;
                    if (!_byZone.TryGetValue(zone, out List<Bid>? list)) _byZone[zone] = list = new List<Bid>();
                    list.Add(bid);
                }
            }
        }

        /// <summary>Whether <paramref name="bid"/> fits where it stands: a group of its tier builds there on the world's own
        /// ground (<see cref="PlanContext.WorldGroundAt"/>).</summary>
        private bool Fits(Bid bid)
        {
            if (_fits.TryGetValue(bid.Key, out bool known)) return known;
            bool fits = Build(bid, _fitCtx) != null;
            _fits[bid.Key] = fits;
            return fits;
        }

        /// <summary>Whether <paramref name="bid"/> wins, the nearest zones asked first: it fits (<see cref="Fits"/>), and no
        /// higher-ranked bid of its tier that fits lies within the spacing the two keep, whether or not that one wins; a cadence
        /// bid also keeps that spacing from every winning rare bid (the set pieces are decided among themselves first).</summary>
        internal bool Wins(Bid bid)
        {
            if (_wins.TryGetValue(bid.Key, out bool known)) return known;
            if (!Fits(bid))
            {
                _wins[bid.Key] = false;
                return false;
            }
            Vector2s home = ZoneSystem.GetZone(bid.Slot.RoadCenter);
            int radius = Mathf.CeilToInt(_reach[bid.Rule] / RoadConstants.ZoneSize);
            bool wins = true;
            for (int ring = 0; ring <= radius && wins; ring++)
                for (int dz = -ring; dz <= ring && wins; dz++)
                    for (int dx = -ring; dx <= ring && wins; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != ring) continue;
                        List<Bid> near = In(new Vector2s(home.x + dx, home.y + dz));
                        for (int i = 0; i < near.Count; i++)
                        {
                            Bid other = near[i];
                            if (other.Tier == bid.Tier ? CompareRank(other, bid) >= 0 : other.Tier != ClutterRarity.Rare) continue;
                            bool roadside = other.Slot.SlotType == ClutterSlotType.Roadside && bid.Slot.SlotType == ClutterSlotType.Roadside;
                            if ((other.At - bid.At).sqrMagnitude >= Sq(SpacingBetween(other.Rule, bid.Rule, roadside, _config))) continue;
                            if (other.Tier != bid.Tier ? !Wins(other) : !Fits(other)) continue;
                            wins = false;
                            break;
                        }
                    }
            _wins[bid.Key] = wins;
            return wins;
        }

        /// <summary>The group a winning bid builds, or null where no rule of its tier fits there.</summary>
        internal ClutterGroupPlan? Built(Bid bid, PlanContext ctx)
        {
            if (_built.TryGetValue(bid.Key, out ClutterGroupPlan? known)) return known;
            ClutterGroupPlan? g = Build(bid, ctx);
            _built[bid.Key] = g;
            return g;
        }

        private static ClutterGroupPlan? Build(Bid bid, PlanContext ctx)
        {
            Heightmap.Biome biome = ctx.BiomeAt(bid.Slot.RoadCenter.x, bid.Slot.RoadCenter.z);
            List<(ClutterRuleSpec rule, float weight)> eligible = EligibleRules(bid.Slot, biome, bid.Tier, ctx, out float total);
            List<RoadClutterIndex.RoadSection> nearSections = ctx.Index.GetSectionsNearZone(ZoneSystem.GetZone(bid.Slot.RoadCenter), 1);
            return TryBuildCandidateForTier(bid.Slot, biome, eligible, total, bid.Tier, nearSections, ctx);
        }
    }

    private static readonly ClutterRarity[] Tiers = { ClutterRarity.Cadence, ClutterRarity.Rare };

    private static float Sq(float v) => v * v;

    /// <summary>The rules of <paramref name="tier"/> a slot may draw, with their weights: the slot's type, the biome, the
    /// grade, and the lights, arches and signs the configuration allows.</summary>
    private static List<(ClutterRuleSpec rule, float weight)> EligibleRules(
        CandidateSlot slot, Heightmap.Biome siteBiome, ClutterRarity tier, PlanContext ctx, out float totalWeight)
    {
        var eligible = new List<(ClutterRuleSpec rule, float weight)>();
        totalWeight = 0f;
        for (int i = 0; i < ctx.ActiveRules.Count; i++)
        {
            ClutterRuleSpec rule = ctx.ActiveRules[i];
            if (rule.Rarity != tier) continue;
            if (!rule.SupportsSlot(slot.SlotType)) continue;
            if (rule.Category == ClutterCategory.Arch && !ctx.Config.AllowArches) continue;
            if (rule.Category == ClutterCategory.Light && !ctx.Config.AllowLights) continue;
            if (rule.Category == ClutterCategory.Sign && !ctx.Config.AllowSigns) continue;
            if (rule.Biomes != Heightmap.Biome.None && siteBiome != Heightmap.Biome.None && (rule.Biomes & siteBiome) == 0)
                continue;
            if (slot.Grade > rule.Placement.MaxGrade) continue;
            if (rule.Placement.Side == ClutterSideRule.SpanRoad && !ctx.Config.AllowArches) continue;
            float w = rule.Weight;
            if (w <= 0f) continue;
            eligible.Add((rule, w));
            totalWeight += w;
        }
        return eligible;
    }

    /// <summary>A slot's bid for <paramref name="tier"/>: the first rule its hash draws there (<see cref="DrawRule"/>).</summary>
    private static bool TryBid(CandidateSlot slot, Heightmap.Biome siteBiome, ClutterRarity tier, PlanContext ctx, out Bid bid)
    {
        bid = default;
        List<(ClutterRuleSpec rule, float weight)> eligible = EligibleRules(slot, siteBiome, tier, ctx, out float total);
        if (eligible.Count == 0 || total <= 0f) return false;
        ulong baseSlotHash = ComputeSlotHash(ctx.WorldSeed, slot.SectionHash, slot.DistDm, 0, slot.SlotType);
        if (!SlotOpens(slot, tier, baseSlotHash)) return false;
        bool allowSignAtFork = AllowsSignAtFork(slot, baseSlotHash);
        string selectSalt = SelectSalt(tier);
        int attempts = Math.Min(4, eligible.Count);
        var remaining = new List<(ClutterRuleSpec rule, float weight)>(eligible);
        float remWeight = total;
        for (int attempt = 0; attempt < attempts && remaining.Count > 0 && remWeight > 0f; attempt++)
        {
            ClutterRuleSpec chosen = DrawRule(baseSlotHash, selectSalt, attempt, remaining, ref remWeight);
            if (slot.SlotType == ClutterSlotType.Intersection && chosen.Category == ClutterCategory.Sign && !allowSignAtFork)
                continue;
            ulong hash = tier == ClutterRarity.Rare ? Avalanche(Mix64(baseSlotHash, RareTierSalt)) : baseSlotHash;
            bid = new Bid(slot, tier, chosen, hash);
            return true;
        }
        return false;
    }

    private static List<CandidateSlot> ExtractCandidateSlots(
        List<RoadClutterIndex.RoadSection> sections,
        List<RoadClutterIndex.ForkCluster> forks,
        List<RoadClutterIndex.ThresholdAnchor> thresholds,
        PlanContext ctx)
    {
        var slots = new List<CandidateSlot>();

        bool wantRoadside = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.Roadside);
        bool wantRest = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.RestLanding);
        bool wantArch = ctx.Config.AllowArches && HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.OverRoadArch);
        bool wantBorder = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BiomeBorder);
        // Intersection slots can host both signs (gated by AllowSigns in EligibleRules) and non-sign waymarkers (cairns, Mistlands roadposts, statues).
        bool wantIntersection = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.Intersection);
        bool wantBridgeEntry = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BridgeEntry);
        bool wantBridgeJob = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BridgeJob);

        // 1. Intersection fork slots
        if (wantIntersection)
        {
            foreach (RoadClutterIndex.ForkCluster fork in forks)
            {
                if (fork.BranchDirections.Count < 3) continue;

                Vector2 primaryDir = fork.BranchDirections[0];
                ulong forkHash = HashCoords(fork.Center.x, fork.Center.z);
                slots.Add(new CandidateSlot(ClutterSlotType.Intersection, fork.Center, primaryDir, 0f, forkHash, 0, fork: fork));
            }
        }

        // 2. BridgeEntry & BridgeJob threshold slots
        if (wantBridgeEntry || wantBridgeJob)
        {
            foreach (RoadClutterIndex.ThresholdAnchor anchor in thresholds)
            {
                if (anchor.SlotType == ClutterSlotType.BridgeEntry && !wantBridgeEntry) continue;
                if (anchor.SlotType == ClutterSlotType.BridgeJob && !wantBridgeJob) continue;
                ulong h = HashCoords(anchor.Position.x, anchor.Position.z);
                slots.Add(new CandidateSlot(anchor.SlotType, anchor.Position, anchor.Tangent, 0f, h, 0, bridgeJobId: anchor.BridgeJobId));
            }
        }

        // 3. Road-section slots (BiomeBorder, OverRoadArch, RestLanding, Roadside)
        if (wantRoadside || wantRest || wantArch || wantBorder)
        {
            foreach (RoadClutterIndex.RoadSection sec in sections)
            {
                if (sec.TotalLength < SectionSlotStrideMeters) continue;
                if (sec.Manual) continue;
                for (float d = SectionSlotStrideMeters * 0.5f; d <= sec.TotalLength - SectionSlotStrideMeters * 0.5f; d += SectionSlotStrideMeters)
                {
                    Vector3 center = sec.SampleAt(d, out Vector2 tangent, out float grade);
                    int distDm = RoadClutterIndex.QuantizeDm(d);

                    // Biome border check
                    if (wantBorder && d >= 6f && d <= sec.TotalLength - 6f)
                    {
                        Vector3 pBefore = sec.SampleAt(d - 6f, out _, out _);
                        Vector3 pAfter = sec.SampleAt(d + 6f, out _, out _);
                        Heightmap.Biome bBefore = ctx.BiomeAt(pBefore.x, pBefore.z);
                        Heightmap.Biome bAfter = ctx.BiomeAt(pAfter.x, pAfter.z);
                        if (bBefore != Heightmap.Biome.None && bAfter != Heightmap.Biome.None && bBefore != bAfter)
                            slots.Add(new CandidateSlot(ClutterSlotType.BiomeBorder, center, tangent, grade, sec.CanonicalGeometryHash, distDm, section: sec, sectionDist: d));
                    }

                    // Over-road arch candidate on a straight gentle stretch (its clearance of structures and forks is its build's)
                    if (wantArch && d >= 8f && d <= sec.TotalLength - 8f && grade <= 0.12f && HeadingChangeOver(sec, d, 12f) < MaxArchHeadingChangeDegrees)
                        slots.Add(new CandidateSlot(ClutterSlotType.OverRoadArch, center, tangent, grade, sec.CanonicalGeometryHash, distDm, section: sec, sectionDist: d));

                    // Gentle stretch scenic pull-off (RestLanding)
                    if (wantRest && grade <= RestLandingMaxGrade)
                    {
                        sec.SampleAt(Mathf.Max(0f, d - 3f), out _, out float g1);
                        sec.SampleAt(Mathf.Min(sec.TotalLength, d + 3f), out _, out float g2);
                        if (g1 <= RestLandingMaxGrade && g2 <= RestLandingMaxGrade)
                            slots.Add(new CandidateSlot(ClutterSlotType.RestLanding, center, tangent, grade, sec.CanonicalGeometryHash, distDm, section: sec, sectionDist: d));
                    }

                    // Plain roadside slot
                    if (wantRoadside)
                        slots.Add(new CandidateSlot(ClutterSlotType.Roadside, center, tangent, grade, sec.CanonicalGeometryHash, distDm, section: sec, sectionDist: d));
                }
            }
        }

        return slots;
    }

    private static bool SlotOpens(CandidateSlot slot, ClutterRarity tier, ulong baseSlotHash) =>
        !(slot.SlotType == ClutterSlotType.RestLanding && tier == ClutterRarity.Cadence
          && DrawUnit(baseSlotHash, "", "", "", "rest-select") > 0.50f);

    private static bool AllowsSignAtFork(CandidateSlot slot, ulong baseSlotHash) =>
        slot.SlotType != ClutterSlotType.Intersection || DrawUnit(baseSlotHash, "", "", "", "fork-select") <= 0.80f;

    private static string SelectSalt(ClutterRarity tier) => tier == ClutterRarity.Rare ? "rare-rule-select" : "rule-select";

    /// <summary>The slot's weighted draw number <paramref name="attempt"/>, without replacement: the rule drawn is taken out of
    /// <paramref name="remaining"/>.</summary>
    private static ClutterRuleSpec DrawRule(ulong baseSlotHash, string selectSalt, int attempt,
        List<(ClutterRuleSpec rule, float weight)> remaining, ref float remWeight)
    {
        string salt = attempt == 0 ? selectSalt : $"{selectSalt}-{attempt}";
        float ruleDraw = DrawUnit(baseSlotHash, "", "", "", salt) * remWeight;
        int pickIdx = remaining.Count - 1;
        float acc = 0f;
        for (int i = 0; i < remaining.Count; i++)
        {
            acc += remaining[i].weight;
            if (ruleDraw <= acc) { pickIdx = i; break; }
        }
        ClutterRuleSpec chosen = remaining[pickIdx].rule;
        remWeight -= remaining[pickIdx].weight;
        remaining.RemoveAt(pickIdx);
        return chosen;
    }

    private static ClutterGroupPlan? TryBuildCandidateForTier(
        CandidateSlot slot,
        Heightmap.Biome siteBiome,
        List<(ClutterRuleSpec rule, float weight)> eligible,
        float totalWeight,
        ClutterRarity tier,
        List<RoadClutterIndex.RoadSection> nearSections,
        PlanContext ctx)
    {
        if (eligible.Count == 0 || totalWeight <= 0f) return null;
        // Slot-level gates drawn once per slot, before the rule draws, so a retry never raises a rate.
        ulong baseSlotHash = ComputeSlotHash(ctx.WorldSeed, slot.SectionHash, slot.DistDm, 0, slot.SlotType);
        if (!SlotOpens(slot, tier, baseSlotHash)) return null;
        bool allowSignAtFork = AllowsSignAtFork(slot, baseSlotHash);

        // Up to 4 weighted draws without replacement, so a wide or flat-only rule drawn on a sloped or narrow shoulder falls
        // back to a compact prop (cairn, fence, torch, milepost) instead of leaving the stretch bare.
        string selectSalt = SelectSalt(tier);
        int maxAttempts = Math.Min(4, eligible.Count);
        var remaining = new List<(ClutterRuleSpec rule, float weight)>(eligible);
        float remWeight = totalWeight;
        for (int attempt = 0; attempt < maxAttempts && remaining.Count > 0 && remWeight > 0f; attempt++)
        {
            ClutterRuleSpec chosen = DrawRule(baseSlotHash, selectSalt, attempt, remaining, ref remWeight);
            if (slot.SlotType == ClutterSlotType.Intersection && chosen.Category == ClutterCategory.Sign && !allowSignAtFork)
                continue;
            ClutterGroupPlan? built = TryBuildCandidateForRule(chosen, slot, baseSlotHash, siteBiome, tier, nearSections, ctx);
            if (built != null)
                return built;
        }
        return null;
    }

    private static ClutterGroupPlan? TryBuildCandidateForRule(
        ClutterRuleSpec chosen,
        CandidateSlot slot,
        ulong baseSlotHash,
        Heightmap.Biome siteBiome,
        ClutterRarity tier,
        List<RoadClutterIndex.RoadSection> nearSections,
        PlanContext ctx)
    {
        // An arch and an arch site keep clear of structures and forks.
        if ((chosen.Placement.Side == ClutterSideRule.SpanRoad || slot.SlotType == ClutterSlotType.OverRoadArch)
            && !IsClearOfStructuresForArch(slot.RoadCenter, ctx))
            return null;

        int sideSign = ResolveSideSign(chosen.Placement.Side, slot, baseSlotHash, ctx);
        ulong slotHash = ComputeSlotHash(ctx.WorldSeed, slot.SectionHash, slot.DistDm, sideSign, slot.SlotType);
        if (tier == ClutterRarity.Rare)
            slotHash = Avalanche(Mix64(slotHash, RareTierSalt));

        // Compute anchor position relative to road edge.
        Vector2 tangent = slot.Tangent.sqrMagnitude > 0.0001f ? slot.Tangent.normalized : new Vector2(1f, 0f);
        Vector2 right = new(tangent.y, -tangent.x);
        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        float corridorHalf = roadHalf + CorridorSafetyMarginMeters;
        float edgeDist = corridorHalf + chosen.Placement.EdgeOffset;

        Vector2 anchor2D = chosen.Placement.Side == ClutterSideRule.SpanRoad
            ? new Vector2(slot.RoadCenter.x, slot.RoadCenter.z)
            : new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + right * (sideSign * edgeDist);

        // For intersections, place the anchor in the outer wedge between branches with +right pointing outward.
        if (slot.SlotType == ClutterSlotType.Intersection && slot.Fork != null)
        {
            Vector2 wedgeDir = ComputeOuterWedgeDirection(slot.Fork);
            if (wedgeDir.sqrMagnitude > 0.01f)
            {
                anchor2D = new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + wedgeDir.normalized * (corridorHalf + chosen.Placement.EdgeOffset);
                right = wedgeDir.normalized;
                tangent = new Vector2(-right.y, right.x);
                sideSign = 1;
            }
        }

        float anchorGroundY = ctx.FinishedGroundAt(anchor2D.x, anchor2D.y);
        if (!ManualRoadDraft.IsFinite(anchorGroundY)) return null;
        if (!RoadWater.BuiltDry(anchorGroundY)) return null;

        // Cross-slope check across the anchor shoulder.
        float crossSlope = SampleCrossSlope(anchor2D, right, ctx.FinishedGroundAt);
        if (!ManualRoadDraft.IsFinite(crossSlope) || crossSlope > chosen.Placement.MaxCrossSlope)
            return null;

        // Minimum flat usable shoulder width check outside the travel corridor.
        if (chosen.Placement.Side != ClutterSideRule.SpanRoad && chosen.Placement.MinShoulderWidth > 0f)
        {
            Vector2 roadCenter2D = new(slot.RoadCenter.x, slot.RoadCenter.z);
            if (chosen.Placement.Side == ClutterSideRule.PairedBothSides)
            {
                if (!HasUsableShoulder(roadCenter2D, right, corridorHalf, chosen.Placement.MinShoulderWidth,
                        chosen.Placement.MaxCrossSlope, chosen.Placement.MaxGroundStep, ctx.FinishedGroundAt)
                    || !HasUsableShoulder(roadCenter2D, -right, corridorHalf, chosen.Placement.MinShoulderWidth,
                        chosen.Placement.MaxCrossSlope, chosen.Placement.MaxGroundStep, ctx.FinishedGroundAt))
                    return null;
            }
            else
            {
                Vector2 outward = slot.SlotType == ClutterSlotType.Intersection && slot.Fork != null
                    ? right
                    : right * sideSign;
                if (!HasUsableShoulder(roadCenter2D, outward, corridorHalf, chosen.Placement.MinShoulderWidth,
                        chosen.Placement.MaxCrossSlope, chosen.Placement.MaxGroundStep, ctx.FinishedGroundAt))
                    return null;
            }
        }

        Vector3 anchorPos = new(anchor2D.x, anchorGroundY, anchor2D.y);
        Vector2s ownerZone = ZoneSystem.GetZone(anchorPos);

        // Roll optional pieces BEFORE testing final geometry and footprint.
        string groupId = $"rc_{slotHash:x16}";
        List<ClutterPiecePlan>? pieces = ResolveGroupPieces(chosen, slot, groupId, slotHash, anchorPos, tangent, right, sideSign, siteBiome, ctx);
        if (pieces == null || pieces.Count == 0) return null;

        // Compute group footprint radius covering every rolled piece.
        float footprintRadius = 0.5f;
        for (int i = 0; i < pieces.Count; i++)
        {
            float d = Vector2.Distance(anchor2D, new Vector2(pieces[i].Position.x, pieces[i].Position.z)) + pieces[i].Radius;
            if (d > footprintRadius) footprintRadius = d;
        }

        // Apply all hard safety and exclusion checks (one owner: PassesHardExclusions).
        if (!PassesHardExclusions(chosen, slot, ownerZone, anchorPos, footprintRadius, pieces, nearSections, ctx))
            return null;

        return new ClutterGroupPlan(
            groupId,
            chosen.PackGuid,
            chosen.Id,
            chosen.Category,
            slot.SlotType,
            chosen.Priority,
            slotHash,
            ownerZone,
            anchorPos,
            footprintRadius,
            chosen.Spacing.Same,
            chosen.Spacing.Category,
            chosen.Spacing.Any,
            slot.BridgeJobId,
            pieces,
            completed: false,
            retired: false,
            rarity: chosen.Rarity,
            maxPerWorld: chosen.MaxPerWorld);
    }

    private static List<ClutterPiecePlan>? ResolveGroupPieces(
        ClutterRuleSpec rule,
        CandidateSlot slot,
        string groupId,
        ulong slotHash,
        Vector3 anchorPos,
        Vector2 tangent,
        Vector2 right,
        int sideSign,
        Heightmap.Biome siteBiome,
        PlanContext ctx)
    {
        var result = new List<ClutterPiecePlan>();
        float baseYaw = Mathf.Atan2(tangent.x, tangent.y) * Mathf.Rad2Deg;

        // A harsh, abandoned wilderness wears its clutter more (the biome overrides, RoadRules.ClutterWorn).
        bool harshBiome = RoadRules.For(siteBiome).ClutterWorn;
        float minHp = harshBiome ? Mathf.Min(rule.RuinProfile.MinHealth, 0.25f) : rule.RuinProfile.MinHealth;
        float maxHp = harshBiome ? Mathf.Min(rule.RuinProfile.MaxHealth, 0.60f) : rule.RuinProfile.MaxHealth;
        if (maxHp < minHp) maxHp = minHp;
        float tiltMax = harshBiome ? Mathf.Min(rule.RuinProfile.TiltJitterDegrees * 1.4f, 14f) : rule.RuinProfile.TiltJitterDegrees;

        // For PairedBothSides, emit mirrored pairs on both shoulders.
        int[] sides = rule.Placement.Side == ClutterSideRule.PairedBothSides
            ? new[] { 1, -1 }
            : new[] { sideSign == 0 ? 1 : sideSign };

        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        float pairEdgeDist = roadHalf + CorridorSafetyMarginMeters + rule.Placement.EdgeOffset;

        IReadOnlyList<Vector2>? forkBranches = slot.SlotType == ClutterSlotType.Intersection && slot.Fork != null
            ? slot.Fork.BranchDirections
            : null;
        int signArmCursor = 0;

        float clampedGroupTilt = Mathf.Clamp(rule.Placement.GroupTiltDegrees, -MaxGroupTiltDegrees, MaxGroupTiltDegrees);
        bool hasGroupTilt = Mathf.Abs(clampedGroupTilt) > 0.01f && rule.Placement.Side != ClutterSideRule.SpanRoad;

        foreach (int curSide in sides)
        {
            string sideSuffix = rule.Placement.Side == ClutterSideRule.PairedBothSides ? (curSide > 0 ? "_r" : "_l") : "";
            Vector2 sideAnchor2D = rule.Placement.Side == ClutterSideRule.PairedBothSides
                ? new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + right * (curSide * pairEdgeDist)
                : new Vector2(anchorPos.x, anchorPos.z);
            float sideAnchorY = rule.Placement.Side == ClutterSideRule.PairedBothSides
                ? ctx.FinishedGroundAt(sideAnchor2D.x, sideAnchor2D.y)
                : anchorPos.y;
            if (!ManualRoadDraft.IsFinite(sideAnchorY) || !RoadWater.BuiltDry(sideAnchorY))
                return null;

            Vector3 tiltPivot = new(sideAnchor2D.x, sideAnchorY, sideAnchor2D.y);
            Vector2 axis2D = right.sqrMagnitude > 0.0001f ? right.normalized : new Vector2(1f, 0f);
            float halfTiltRad = clampedGroupTilt * 0.5f * Mathf.Deg2Rad;
            float sinHalf = Mathf.Sin(halfTiltRad);
            Quaternion groupTiltRot = hasGroupTilt
                ? new Quaternion(axis2D.x * sinHalf, 0f, axis2D.y * sinHalf, Mathf.Cos(halfTiltRad))
                : Quaternion.identity;

            for (int i = 0; i < rule.Pieces.Count; i++)
            {
                ClutterPieceSpec p = rule.Pieces[i];
                string pieceId = p.Id + sideSuffix;

                // Roll optional pieces deterministically; mandatory pieces are never removed.
                if (!p.IsMandatory)
                {
                    float keepChance = p.OptionalChance * (1f - rule.RuinProfile.MissingPieceChance);
                    if (DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "opt") > keepChance)
                        continue;
                }

                // For single-side rules (Either, UphillOnly, DownhillOnly), rotate the entire vignette rigidly 180 deg
                // around the side anchor on the left shoulder (curSide < 0) so asymmetric brackets, pitched braces,
                // roofs, benches, and statues stay attached and face the road identically on both sides.
                // For PairedBothSides (bridge-head pairs), keep Along unflipped so wing walls trail behind the bridge on both sides.
                bool rigidFlip = curSide < 0
                    && rule.Placement.Side != ClutterSideRule.SpanRoad
                    && rule.Placement.Side != ClutterSideRule.PairedBothSides;
                float alongOffset = rigidFlip ? -p.Along : p.Along;
                float acrossOffset = rule.Placement.Side == ClutterSideRule.SpanRoad ? p.Across : p.Across * curSide;
                Vector2 world2D;
                float localBaseYaw = baseYaw;
                bool followCurve = rule.Placement.FollowRoadCurve
                    && slot.Section != null
                    && rule.Placement.Side != ClutterSideRule.SpanRoad
                    && slot.SlotType != ClutterSlotType.Intersection;
                if (followCurve)
                {
                    float curveStationAlong = p.CurveAlong.HasValue
                        ? (rigidFlip ? -p.CurveAlong.Value : p.CurveAlong.Value)
                        : alongOffset;
                    float residualAlong = alongOffset - curveStationAlong;
                    float targetDist = slot.SectionDist + curveStationAlong;
                    float clampedDist = Mathf.Clamp(targetDist, 0f, slot.Section!.TotalLength);
                    float excess = targetDist - clampedDist;
                    Vector3 curveCenter = slot.Section.SampleAt(clampedDist, out Vector2 curveTangent, out _);
                    curveTangent = curveTangent.sqrMagnitude > 0.0001f ? curveTangent.normalized : tangent;
                    Vector2 curveRight = new(curveTangent.y, -curveTangent.x);
                    world2D = new Vector2(curveCenter.x, curveCenter.z)
                        + curveTangent * (excess + residualAlong)
                        + curveRight * (curSide * pairEdgeDist + acrossOffset);
                    localBaseYaw = Mathf.Atan2(curveTangent.x, curveTangent.y) * Mathf.Rad2Deg;
                }
                else
                {
                    world2D = sideAnchor2D + tangent * alongOffset + right * acrossOffset;
                }

                ClutterAnchorYMode effectiveYMode = p.AnchorYMode ?? rule.Placement.AnchorYMode;
                float pieceGroundY = (p.Role == ClutterPieceRole.OverheadSpan || effectiveYMode == ClutterAnchorYMode.GroupAnchor)
                    ? sideAnchorY
                    : ctx.FinishedGroundAt(world2D.x, world2D.y);
                if (!ManualRoadDraft.IsFinite(pieceGroundY))
                {
                    if (p.IsMandatory) return null;
                    continue;
                }

                float worldY = pieceGroundY + p.Y;
                float yaw = rigidFlip
                    ? localBaseYaw + p.Yaw + 180f
                    : localBaseYaw + (curSide < 0 && rule.Placement.Side == ClutterSideRule.PairedBothSides ? -p.Yaw : p.Yaw);
                float pitch = p.Pitch;
                float roll = p.Roll;
                // Procedural signs always spawn blank for players to label themselves with E.
                const string signText = "";

                if (p.Role == ClutterPieceRole.SignArm)
                {
                    if (slot.SlotType == ClutterSlotType.Intersection)
                    {
                        if (forkBranches == null || signArmCursor >= forkBranches.Count)
                        {
                            if (p.IsMandatory) return null;
                            continue;
                        }
                        Vector2 branchDir = forkBranches[signArmCursor++];
                        if (p.CantileverMeters > 0f)
                        {
                            // Fingerpost style (matching vanilla WoodFarm1): plank long axis (+X) points straight down branchDir.
                            Vector2 bNorm = branchDir.sqrMagnitude > 0.0001f ? branchDir.normalized : tangent;
                            world2D += bNorm * p.CantileverMeters;
                            yaw = Mathf.Atan2(bNorm.x, bNorm.y) * Mathf.Rad2Deg - 90f;
                        }
                        else
                        {
                            yaw = Mathf.Atan2(branchDir.x, branchDir.y) * Mathf.Rad2Deg;
                        }
                    }
                    else
                    {
                        if (signArmCursor > 0 && !p.IsMandatory)
                            continue;
                        if (p.CantileverMeters > 0f)
                        {
                            float yawRad0 = (yaw + 90f) * Mathf.Deg2Rad;
                            world2D += new Vector2(Mathf.Sin(yawRad0), Mathf.Cos(yawRad0)) * p.CantileverMeters;
                        }
                        signArmCursor++;
                    }
                }
                else if (tiltMax > 0f && !hasGroupTilt && p.Role != ClutterPieceRole.OverheadSpan)
                {
                    pitch += (DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "pitch") * 2f - 1f) * tiltMax;
                    roll += (DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "roll") * 2f - 1f) * tiltMax;
                }

                float hpT = DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "hp");
                float health = Mathf.Clamp(Mathf.Lerp(minHp, maxHp, hpT), 0.10f, 1.0f);

                // Fueled fireplaces/torches/braziers always spawn burnt-out (0 fuel) as if long abandoned;
                // fuel-free eternal lights (Dvergr lanterns, mist torches, bog candles, etc.) glow naturally without fuel,
                // and always-lit mods automatically light fueled pieces on their own.
                const float initialFuel = 0f;

                Vector3 rawPos = new(world2D.x, worldY, world2D.y);
                Vector3 frontRawPos = rawPos;
                Vector3 frontNormal = Vector3.zero;
                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float yawRad = yaw * Mathf.Deg2Rad;
                    frontNormal = new Vector3(Mathf.Sin(yawRad), 0f, Mathf.Cos(yawRad));
                    frontRawPos = rawPos + frontNormal * DoubleSidedSignHalfOffset;
                }

                ApplyRigidGroupTilt(hasGroupTilt, tiltPivot, groupTiltRot, frontRawPos, yaw, pitch, roll,
                    out Vector3 finalPos, out float finalYaw, out float finalPitch, out float finalRoll);

                float pieceRadius = RoadClutterCatalog.PieceFootprintRadius(p);
                bool pieceTerrainSeated = p.Role != ClutterPieceRole.OverheadSpan && effectiveYMode == ClutterAnchorYMode.Terrain;
                string pieceKey = $"{groupId}:{pieceId}";
                // A vine piece is hung through its owner (Vines.Hang), at the place and turn the pack gives it.
                StructurePiece? hung = Vines.Is(p.Prefab) ? Vines.Hang(finalPos, finalPitch, NormalizeAngle(finalYaw), finalRoll) : null;
                result.Add(new ClutterPiecePlan(
                    pieceKey,
                    pieceId,
                    hung?.Prefab ?? p.Prefab,
                    p.Role,
                    hung?.Position ?? finalPos,
                    hung?.YawDegrees ?? NormalizeAngle(finalYaw),
                    hung?.PitchDegrees ?? finalPitch,
                    hung?.RollDegrees ?? finalRoll,
                    health,
                    initialFuel,
                    signText,
                    pieceRadius,
                    pieceTerrainSeated));

                // Double-sided SignArm: emit a 180-degree rotated back-face sign on the opposite side of the post/beam.
                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float backYawRaw = NormalizeAngle(yaw + 180f);
                    Vector3 backRawPos = rawPos - frontNormal * DoubleSidedSignHalfOffset;
                    ApplyRigidGroupTilt(hasGroupTilt, tiltPivot, groupTiltRot, backRawPos, backYawRaw, pitch, roll,
                        out Vector3 backPos, out float backYaw, out float backPitch, out float backRoll);

                    string backId = pieceId + "_back";
                    result.Add(new ClutterPiecePlan(
                        $"{groupId}:{backId}",
                        backId,
                        p.Prefab,
                        p.Role,
                        backPos,
                        NormalizeAngle(backYaw),
                        backPitch,
                        backRoll,
                        health,
                        initialFuel,
                        "",
                        pieceRadius,
                        pieceTerrainSeated));
                }
            }
        }

        // Deterministic optional vine ornament when RuinProfile.VineChance > 0 and the vine prefab is available.
        // Always drapes flush against the host upright masonry/wall/post face (local +Z into the host, leaves facing
        // outward toward the road) — never a random 0..360 yaw that juts edge-on out of a wall.
        if (result.Count > 0 && rule.RuinProfile.VineChance > 0f)
        {
            ClutterPiecePlan? hostProp = FindAutoVineHost(result);
            if (hostProp != null && DrawUnit(slotHash, rule.PackGuid, rule.Id, "vine", "vine") <= rule.RuinProfile.VineChance)
            {
                ComputeFlushVinePose(hostProp, slot.RoadCenter, out Vector3 vinePos, out float vineYaw);
                StructurePiece vine = Vines.Hang(vinePos, 0f, vineYaw, Vines.Hanging);
                if (RoadClutterCatalog.PrefabExistsInScene(vine.Prefab))
                    result.Add(new ClutterPiecePlan(
                        $"{groupId}:vine",
                        "vine",
                        vine.Prefab,
                        ClutterPieceRole.Prop,
                        vine.Position,
                        vine.YawDegrees,
                        vine.PitchDegrees,
                        vine.RollDegrees,
                        1f,
                        0f,
                        "",
                        RoadClutterCatalog.PieceFootprintRadius(new ClutterPieceSpec { Prefab = vine.Prefab }),
                        hostProp.TerrainSeated));
            }
        }

        return result.Count > 0 ? result : null;
    }

    private static ClutterPiecePlan? FindAutoVineHost(List<ClutterPiecePlan> pieces)
    {
        for (int i = 0; i < pieces.Count; i++)
        {
            ClutterPiecePlan p = pieces[i];
            if (p.Role != ClutterPieceRole.Prop) continue;
            if (Vines.Is(p.Prefab)) continue;
            if (!BuriedPieces.BoundsOf(p.Prefab, out Vector3 min, out Vector3 max)) continue;
            // Only hang vertical vines on upright walls, pillars, or posts (>= 0.95 m tall) with solid masonry/wood faces.
            if (max.y - min.y < 0.95f) continue;
            if (RoadClutterCatalog.IsLightPrefab(p.Prefab)) continue;
            return p;
        }
        return null;
    }

    private static void ComputeFlushVinePose(ClutterPiecePlan host, Vector3 roadCenter, out Vector3 vinePos, out float vineYaw)
    {
        BuriedPieces.BoundsOf(host.Prefab, out Vector3 min, out Vector3 max);
        float sizeX = max.x - min.x;
        float sizeZ = max.z - min.z;

        // Pick the broad face normal of the host (local Z when wide along X, else local X) pointing toward the road.
        float hostYawRad = host.YawDegrees * Mathf.Deg2Rad;
        Vector2 localZ = new(Mathf.Sin(hostYawRad), Mathf.Cos(hostYawRad));
        Vector2 localX = new(Mathf.Cos(hostYawRad), -Mathf.Sin(hostYawRad));
        Vector2 toRoad = new Vector2(roadCenter.x - host.Position.x, roadCenter.z - host.Position.z);
        if (toRoad.sqrMagnitude < 0.0001f) toRoad = -localZ;

        Vector2 faceOutward;
        float faceDist;
        if (sizeX >= sizeZ)
        {
            // Wide along local X -> vertical faces have normals +localZ (at max.z) and -localZ (at min.z).
            if (Vector2.Dot(localZ, toRoad) >= 0f)
            {
                faceOutward = localZ;
                faceDist = Mathf.Max(0.10f, max.z);
            }
            else
            {
                faceOutward = -localZ;
                faceDist = Mathf.Max(0.10f, -min.z);
            }
        }
        else
        {
            if (Vector2.Dot(localX, toRoad) >= 0f)
            {
                faceOutward = localX;
                faceDist = Mathf.Max(0.10f, max.x);
            }
            else
            {
                faceOutward = -localX;
                faceDist = Mathf.Max(0.10f, -min.x);
            }
        }

        // Local +Z of vines points INTO the host (-faceOutward); leaves on local -Z face +faceOutward (toward the road).
        Vector2 intoHost = -faceOutward;
        vineYaw = NormalizeAngle(Mathf.Atan2(intoHost.x, intoHost.y) * Mathf.Rad2Deg);
        float centerY = host.Position.y + (min.y + max.y) * 0.5f;
        float offset = Mathf.Max(0.05f, faceDist - 0.04f);
        vinePos = new Vector3(
            host.Position.x + faceOutward.x * offset,
            centerY,
            host.Position.z + faceOutward.y * offset);
    }

    private static void ApplyRigidGroupTilt(
        bool hasGroupTilt,
        Vector3 pivot,
        Quaternion groupTiltRot,
        Vector3 rawPos,
        float rawYaw,
        float rawPitch,
        float rawRoll,
        out Vector3 finalPos,
        out float finalYaw,
        out float finalPitch,
        out float finalRoll)
    {
        if (!hasGroupTilt)
        {
            finalPos = rawPos;
            finalYaw = rawYaw;
            finalPitch = rawPitch;
            finalRoll = rawRoll;
            return;
        }
        finalPos = pivot + groupTiltRot * (rawPos - pivot);
        Quaternion combined = groupTiltRot * Quaternion.Euler(rawPitch, rawYaw, rawRoll);
        Vector3 euler = combined.eulerAngles;
        finalPitch = NormalizeSignedAngle(euler.x);
        finalYaw = NormalizeAngle(euler.y);
        finalRoll = NormalizeSignedAngle(euler.z);
    }

    /// <summary>
    /// The one owner of hard safety and exclusion checks for RoadClutter candidates (docs/OWNERS.md):
    /// single-zone containment, water/ground-step limits, full travel corridor protection, overhead arch headroom,
    /// crossings/viaducts/staircases/uncompleted bridge-job envelopes, and location protection footprints.
    /// </summary>
    public static bool PassesHardExclusions(
        ClutterRuleSpec rule,
        Vector2s ownerZone,
        Vector3 anchorPos,
        float footprintRadius,
        IReadOnlyList<ClutterPiecePlan> pieces,
        IReadOnlyList<RoadClutterIndex.RoadSection> nearSections,
        PlanContext ctx) =>
        PassesHardExclusions(rule, new CandidateSlot(rule.Slots[0], anchorPos, new Vector2(1f, 0f), 0f, 0, 0),
            ownerZone, anchorPos, footprintRadius, pieces, nearSections, ctx);

    private static bool PassesHardExclusions(
        ClutterRuleSpec rule,
        CandidateSlot slot,
        Vector2s ownerZone,
        Vector3 anchorPos,
        float footprintRadius,
        IReadOnlyList<ClutterPiecePlan> pieces,
        IReadOnlyList<RoadClutterIndex.RoadSection> nearSections,
        PlanContext ctx)
    {
        // 1. Single-zone containment: keep entire group and clearance footprint inside one zone.
        Vector3 zoneCenter = ZoneSystem.GetZonePos(ownerZone);
        if (Mathf.Abs(anchorPos.x - zoneCenter.x) + footprintRadius > ZoneHalfInterior
            || Mathf.Abs(anchorPos.z - zoneCenter.z) + footprintRadius > ZoneHalfInterior)
            return false;

        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        float corridorHalf = roadHalf + CorridorSafetyMarginMeters;
        float highestCorridorGround = anchorPos.y;

        if (rule.Placement.Side == ClutterSideRule.SpanRoad)
        {
            // Measure highest road surface point across the corridor at the arch center.
            Vector2 right = new(slot.Tangent.y, -slot.Tangent.x);
            for (float offset = -corridorHalf; offset <= corridorHalf; offset += 1f)
            {
                Vector2 sample = new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + right * offset;
                float g = ctx.FinishedGroundAt(sample.x, sample.y);
                if (!ManualRoadDraft.IsFinite(g) || !RoadWater.BuiltDry(g)) return false;
                if (g > highestCorridorGround) highestCorridorGround = g;
            }
            if (slot.RoadCenter.y > highestCorridorGround) highestCorridorGround = slot.RoadCenter.y;
        }

        for (int i = 0; i < pieces.Count; i++)
        {
            ClutterPiecePlan piece = pieces[i];
            Vector2 p2 = new(piece.Position.x, piece.Position.z);

            // Piece footprint stays inside owner zone.
            if (Mathf.Abs(p2.x - zoneCenter.x) + piece.Radius > ZoneHalfInterior
                || Mathf.Abs(p2.y - zoneCenter.z) + piece.Radius > ZoneHalfInterior)
                return false;

            // Finished ground, water & step check.
            float g = ctx.FinishedGroundAt(p2.x, p2.y);
            if (!ManualRoadDraft.IsFinite(g) || !RoadWater.BuiltDry(g))
                return false;

            if (piece.Role != ClutterPieceRole.OverheadSpan)
            {
                // Protect the full travel corridor of ALL nearby roads (bends, junctions, parallel roads) and measure
                // the adjacent road elevation right beside this piece.
                float minDistToRoad = DistanceToNearestRoad(p2, nearSections, out float nearestRoadY);
                if (minDistToRoad < CorridorClearance(RoadConstants.RoadWidth, piece.Radius))
                    return false;

                // Rigid GroupAnchor assemblies must stay within MaxGroundStep of their shared anchorPos.y so corners
                // never float or bury; independent Terrain-seated pieces (torches, fences, boulders, colonnades, or
                // per-piece Terrain overrides) follow uphill/downhill roads naturally and check step against nearestRoadY.
                bool terrainSeated = piece.TerrainSeated || rule.Placement.AnchorYMode == ClutterAnchorYMode.Terrain;
                float refY = terrainSeated && ManualRoadDraft.IsFinite(nearestRoadY) ? nearestRoadY : anchorPos.y;
                float maxStep = terrainSeated ? Mathf.Max(rule.Placement.MaxGroundStep, 1.0f) : rule.Placement.MaxGroundStep;
                if (Mathf.Abs(g - refY) > maxStep)
                    return false;
            }
            else
            {
                // OverheadSpan pieces must satisfy full vertical headroom clearance over the highest corridor point.
                float pieceBottomY = piece.Position.y + RoadClutterCatalog.PieceMinLocalY(piece.Prefab);
                float requiredHeadroom = Mathf.Max(MinArchHeadroomMeters, rule.Placement.MinClearHeadroom);
                if (pieceBottomY < highestCorridorGround + requiredHeadroom)
                    return false;
            }

            // Protected location footprints (never place inside locations or their entrances).
            if (ctx.OverlapsLocation(p2, piece.Radius + 0.5f))
                return false;

            // Crossings / bridges / viaducts exclusion.
            if (OverlapsCrossingEnvelope(p2, piece.Radius, slot.SlotType, ctx.Crossings))
                return false;

            // Staircase envelope exclusion (delegates to StairStructures.PiecesNear when available).
            if (OverlapsStaircaseEnvelope(p2, piece.Radius, slot.SlotType, ctx))
                return false;

            // Planned bridge/viaduct/stair piece footprints (piers, abutments, approach ramps).
            if (ctx.HasNearbyStructurePiece != null && ctx.HasNearbyStructurePiece(p2, piece.Radius + StructurePad(slot.SlotType)))
                return false;

            // Uncompleted BridgeJob build corridor exclusion (the bridge jobs owner's rule).
            if (RoadClutterBridgeJobs.IsPointInUncompletedJobCorridor(piece.Position, piece.Radius))
                return false;
        }

        return true;
    }

    /// <summary>
    /// The distance two rules' groups keep (docs/OWNERS.md): the wider of their own spacings (any rule, then the same category,
    /// then the same rule), the open-road window between two cadence pieces beside the road (<paramref name="roadside"/>: both
    /// roadside slots), and the arch spacing between two arches, the density's scale applied.
    /// </summary>
    internal static float SpacingBetween(ClutterRuleSpec a, ClutterRuleSpec b, bool roadside, RoadClutterConfig config)
    {
        float scale = config.SpacingScale;
        float d = Mathf.Max(a.Spacing.Any, b.Spacing.Any) * scale;
        if (a.Category == b.Category)
            d = Mathf.Max(d, Mathf.Max(a.Spacing.Category, b.Spacing.Category) * scale);
        if (string.Equals(a.PackGuid, b.PackGuid, StringComparison.Ordinal) && string.Equals(a.Id, b.Id, StringComparison.Ordinal))
            d = Mathf.Max(d, Mathf.Max(a.Spacing.Same, b.Spacing.Same) * scale);
        if (roadside && a.Rarity == ClutterRarity.Cadence && b.Rarity == ClutterRarity.Cadence)
            d = Mathf.Max(d, config.OpenRoadBudgetWindowMeters);
        if (a.Category == ClutterCategory.Arch && b.Category == ClutterCategory.Arch)
            d = Mathf.Max(d, config.ArchSpacingMeters);
        return d;
    }

    /// <summary>Whether two groups' footprints meet (their radii and half a metre between).</summary>
    private static bool FootprintsMeet(ClutterGroupPlan a, ClutterGroupPlan b) =>
        Vector2.Distance(a.Anchor2D, b.Anchor2D) < a.FootprintRadius + b.FootprintRadius + 0.5f;

    /// <summary>A bid's rank, highest first: priority, then hash, then the slot's identity.</summary>
    private static int CompareRank(Bid a, Bid b)
    {
        int c = b.Rule.Priority.CompareTo(a.Rule.Priority);
        if (c != 0) return c;
        c = a.Hash.CompareTo(b.Hash);
        if (c != 0) return c;
        c = a.Slot.SectionHash.CompareTo(b.Slot.SectionHash);
        if (c != 0) return c;
        c = a.Slot.DistDm.CompareTo(b.Slot.DistDm);
        if (c != 0) return c;
        c = a.Slot.SlotType.CompareTo(b.Slot.SlotType);
        if (c != 0) return c;
        return a.Tier.CompareTo(b.Tier);
    }

    private static float DistanceToNearestRoad(Vector2 point, IReadOnlyList<RoadClutterIndex.RoadSection> sections, out float nearestRoadY)
    {
        float bestSq = float.PositiveInfinity;
        nearestRoadY = float.NaN;
        for (int s = 0; s < sections.Count; s++)
        {
            RoadClutterIndex.RoadSection sec = sections[s];
            if (point.x < sec.MinX - 16f || point.x > sec.MaxX + 16f || point.y < sec.MinZ - 16f || point.y > sec.MaxZ + 16f)
                continue;
            Vector3[] pts = sec.Points;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Vector2 a = new(pts[i].x, pts[i].z);
                Vector2 b = new(pts[i + 1].x, pts[i + 1].z);
                float dSq = PointToSegmentDistanceSq(point, a, b, out float t);
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    nearestRoadY = Mathf.Lerp(pts[i].y, pts[i + 1].y, t);
                }
            }
        }
        return float.IsPositiveInfinity(bestSq) ? float.PositiveInfinity : Mathf.Sqrt(bestSq);
    }

    internal static bool OverlapsCrossingEnvelope(Vector2 p, float radius, ClutterSlotType slotType, IReadOnlyList<RoadCrossing> crossings)
    {
        float basePad = slotType == ClutterSlotType.BridgeEntry ? 0.25f : 2.5f;
        float endExtend = slotType == ClutterSlotType.BridgeEntry ? 0f : 2.0f;
        for (int i = 0; i < crossings.Count; i++)
        {
            RoadCrossing c = crossings[i];
            bool isViaduct = c.ValleyJump || c.Kit == BridgeStructures.Kit.DvergrViaduct;
            float viaductExtra = isViaduct ? 2.5f : 0f;
            float deckHalf = Mathf.Max(RoadConstants.RoadWidth * 0.5f, BridgeLayout.DeckHalfWidth);
            float halfW = deckHalf + basePad + viaductExtra + radius;
            Vector2 a = c.FromBank;
            Vector2 b = c.ToBank;
            if (endExtend > 0f)
            {
                Vector2 dir = b - a;
                float len = dir.magnitude;
                if (len > 0.1f)
                {
                    Vector2 unit = dir * (1f / len);
                    a -= unit * endExtend;
                    b += unit * endExtend;
                }
            }
            if (PointToSegmentDistanceSq(p, a, b) < halfW * halfW)
                return true;
        }
        return false;
    }

    /// <summary>How far clear of a road's centre line a piece of <paramref name="pieceRadius"/> stands: the road's
    /// half-width and <see cref="CorridorSafetyMarginMeters"/> past it. The one corridor test of planning and reconciling.</summary>
    internal static float CorridorClearance(float roadWidth, float pieceRadius) =>
        roadWidth * 0.5f + CorridorSafetyMarginMeters + pieceRadius;

    /// <summary>A piece's clearance round a staircase's pieces, past its own radius: less at a bridge or stair threshold slot.</summary>
    internal static float StairPad(ClutterSlotType slotType) => slotType == ClutterSlotType.BridgeEntry ? 1.5f : 3.5f;

    /// <summary>A piece's clearance round a planned structure's pieces, past its own radius: less at a threshold slot.</summary>
    internal static float StructurePad(ClutterSlotType slotType) => slotType == ClutterSlotType.BridgeEntry ? 1.25f : 2.5f;

    private static bool OverlapsStaircaseEnvelope(Vector2 p, float radius, ClutterSlotType slotType, PlanContext ctx)
    {
        float reach = StairPad(slotType) + radius;
        if (ctx.HasNearbyStairPiece != null)
            return ctx.HasNearbyStairPiece(p, reach);

        float padSq = reach * reach;
        IReadOnlyList<StairRun> staircases = ctx.Staircases;
        for (int i = 0; i < staircases.Count; i++)
        {
            StairRun run = staircases[i];
            if (run.Pieces == null || run.Pieces.Count == 0) continue;
            if (Vector2.Distance(p, run.From) > 400f && Vector2.Distance(p, run.To) > 400f)
                continue;
            for (int k = 0; k < run.Pieces.Count; k++)
            {
                Vector3 sp = run.Pieces[k].Position;
                float dx = p.x - sp.x, dz = p.y - sp.z;
                if (dx * dx + dz * dz < padSq) return true;
            }
        }
        return false;
    }

    private static bool IsClearOfStructuresForArch(Vector3 center, PlanContext ctx)
    {
        Vector2 p = new(center.x, center.z);
        float minSq = MinArchStructureClearanceMeters * MinArchStructureClearanceMeters;

        for (int i = 0; i < ctx.Crossings.Count; i++)
            if (PointToSegmentDistanceSq(p, ctx.Crossings[i].FromBank, ctx.Crossings[i].ToBank) < minSq)
                return false;

        if (ctx.HasNearbyStairPiece != null)
        {
            if (ctx.HasNearbyStairPiece(p, MinArchStructureClearanceMeters))
                return false;
        }
        else
        {
            for (int i = 0; i < ctx.Staircases.Count; i++)
            {
                StairRun run = ctx.Staircases[i];
                if (run.Pieces == null || run.Pieces.Count == 0) continue;
                Vector3 a = run.Pieces[0].Position;
                Vector3 b = run.Pieces[run.Pieces.Count - 1].Position;
                if (PointToSegmentDistanceSq(p, new Vector2(a.x, a.z), new Vector2(b.x, b.z)) < minSq)
                    return false;
            }
        }

        if (ctx.HasNearbyStructurePiece != null && ctx.HasNearbyStructurePiece(p, MinArchStructureClearanceMeters))
            return false;

        List<RoadClutterIndex.ForkCluster> nearForks = ctx.Index.GetForksNearZone(ZoneSystem.GetZone(center), 1);
        for (int i = 0; i < nearForks.Count; i++)
        {
            Vector3 fc = nearForks[i].Center;
            float dx = p.x - fc.x, dz = p.y - fc.z;
            if (dx * dx + dz * dz < minSq) return false;
        }

        return true;
    }

    private static bool HasUsableShoulder(
        Vector2 roadCenter2D,
        Vector2 outwardDir,
        float corridorHalf,
        float minShoulderWidth,
        float maxCrossSlope,
        float maxGroundStep,
        Func<float, float, float> groundAt)
    {
        if (outwardDir.sqrMagnitude < 0.0001f) return false;
        Vector2 dir = outwardDir.normalized;
        Vector2 startPt = roadCenter2D + dir * corridorHalf;
        float prevY = groundAt(startPt.x, startPt.y);
        if (!ManualRoadDraft.IsFinite(prevY) || !RoadWater.BuiltDry(prevY))
            return false;

        float edgeY = prevY;
        const float Step = 0.5f;
        int steps = Mathf.Max(1, Mathf.CeilToInt(minShoulderWidth / Step));
        float stepLen = minShoulderWidth / steps;
        for (int i = 1; i <= steps; i++)
        {
            float d = corridorHalf + stepLen * i;
            Vector2 pt = roadCenter2D + dir * d;
            float y = groundAt(pt.x, pt.y);
            if (!ManualRoadDraft.IsFinite(y) || !RoadWater.BuiltDry(y))
                return false;
            if (Mathf.Abs(y - prevY) / stepLen > maxCrossSlope)
                return false;
            if (Mathf.Abs(y - edgeY) > (stepLen * i) * maxCrossSlope + maxGroundStep)
                return false;
            prevY = y;
        }
        return true;
    }

    private static float HeadingChangeOver(RoadClutterIndex.RoadSection sec, float centerDist, float windowMeters)
    {
        sec.SampleAt(Mathf.Max(0f, centerDist - windowMeters * 0.5f), out Vector2 t0, out _);
        sec.SampleAt(Mathf.Min(sec.TotalLength, centerDist + windowMeters * 0.5f), out Vector2 t1, out _);
        float dot = Mathf.Clamp(Vector2.Dot(t0, t1), -1f, 1f);
        return (float)Math.Acos(dot) * Mathf.Rad2Deg;
    }

    private static float SampleCrossSlope(Vector2 anchor, Vector2 right, Func<float, float, float> groundAt)
    {
        float gL = groundAt(anchor.x - right.x * 1.5f, anchor.y - right.y * 1.5f);
        float gR = groundAt(anchor.x + right.x * 1.5f, anchor.y + right.y * 1.5f);
        if (!ManualRoadDraft.IsFinite(gL) || !ManualRoadDraft.IsFinite(gR)) return float.NaN;
        return Mathf.Abs(gR - gL) / 3.0f;
    }

    private static int ResolveSideSign(ClutterSideRule sideRule, CandidateSlot slot, ulong baseHash, PlanContext ctx)
    {
        if (sideRule == ClutterSideRule.SpanRoad) return 0;
        if (sideRule == ClutterSideRule.PairedBothSides) return 1;

        Vector2 right = new(slot.Tangent.y, -slot.Tangent.x);
        float offset = RoadConstants.RoadWidth * 0.5f + CorridorSafetyMarginMeters + 1.5f;
        float gR = ctx.FinishedGroundAt(slot.RoadCenter.x + right.x * offset, slot.RoadCenter.z + right.y * offset);
        float gL = ctx.FinishedGroundAt(slot.RoadCenter.x - right.x * offset, slot.RoadCenter.z - right.y * offset);

        if (sideRule == ClutterSideRule.UphillOnly && ManualRoadDraft.IsFinite(gR) && ManualRoadDraft.IsFinite(gL))
            return gR >= gL ? 1 : -1;
        if (sideRule == ClutterSideRule.DownhillOnly && ManualRoadDraft.IsFinite(gR) && ManualRoadDraft.IsFinite(gL))
            return gR <= gL ? 1 : -1;

        return DrawUnit(baseHash, "", "", "", "side") < 0.5f ? 1 : -1;
    }

    private static Vector2 ComputeOuterWedgeDirection(RoadClutterIndex.ForkCluster fork)
    {
        // Sort branch angles and pick the bisector of the widest angular gap (outer wedge outside turning sweep).
        var angles = new List<float>(fork.BranchDirections.Count);
        for (int i = 0; i < fork.BranchDirections.Count; i++)
            angles.Add(Mathf.Atan2(fork.BranchDirections[i].y, fork.BranchDirections[i].x));
        angles.Sort();

        float bestGap = -1f;
        float bestMid = 0f;
        for (int i = 0; i < angles.Count; i++)
        {
            float a = angles[i];
            float b = i + 1 < angles.Count ? angles[i + 1] : angles[0] + Mathf.PI * 2f;
            float gap = b - a;
            if (gap > bestGap)
            {
                bestGap = gap;
                bestMid = a + gap * 0.5f;
            }
        }
        return new Vector2(Mathf.Cos(bestMid), Mathf.Sin(bestMid));
    }

    private static bool HasAnyRuleFor(IReadOnlyList<ClutterRuleSpec> rules, ClutterSlotType slotType)
    {
        for (int i = 0; i < rules.Count; i++)
            if (rules[i].SupportsSlot(slotType)) return true;
        return false;
    }

    private static float PointToSegmentDistanceSq(Vector2 p, Vector2 a, Vector2 b) =>
        PointToSegmentDistanceSq(p, a, b, out _);

    private static float PointToSegmentDistanceSq(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 0.00001f) { t = 0f; return (p - a).sqrMagnitude; }
        t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        Vector2 closest = a + ab * t;
        return (p - closest).sqrMagnitude;
    }

    private static float NormalizeAngle(float deg) => ((deg % 360f) + 360f) % 360f;

    private static float NormalizeSignedAngle(float deg)
    {
        float a = NormalizeAngle(deg);
        return a > 180f ? a - 360f : a;
    }

    // ---- Deterministic FNV-1a 64-bit hashing & draws (never uses string.GetHashCode or UnityEngine.Random) ----

    /// <summary>Mixed into a slot's hash for its rare tier, so the two tiers at one slot rank apart.</summary>
    private const ulong RareTierSalt = 0x52415245UL;
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static ulong ComputeSlotHash(int worldSeed, ulong sectionHash, int distDm, int sideSign, ClutterSlotType slotType)
    {
        unchecked
        {
            ulong h = FnvOffset;
            h = Mix64(h, (ulong)(uint)worldSeed);
            h = Mix64(h, sectionHash);
            h = Mix64(h, (ulong)(uint)distDm);
            h = Mix64(h, (ulong)(uint)(sideSign + 2));
            h = Mix64(h, (ulong)(uint)slotType);
            return Avalanche(h);
        }
    }

    private static ulong HashCoords(float x, float z)
    {
        unchecked
        {
            ulong h = FnvOffset;
            h = Mix64(h, (ulong)(uint)RoadClutterIndex.QuantizeDm(x));
            h = Mix64(h, (ulong)(uint)RoadClutterIndex.QuantizeDm(z));
            return Avalanche(h);
        }
    }

    public static float DrawUnit(ulong slotHash, string packGuid, string ruleId, string pieceId, string salt)
    {
        unchecked
        {
            ulong h = Mix64(FnvOffset, slotHash);
            h = MixString(h, packGuid);
            h = MixString(h, ruleId);
            h = MixString(h, pieceId);
            h = MixString(h, salt);
            h = Avalanche(h);
            return (h >> 40) / (float)(1UL << 24);
        }
    }

    private static ulong Mix64(ulong h, ulong v)
    {
        unchecked
        {
            h ^= v;
            h *= FnvPrime;
            return h;
        }
    }

    private static ulong MixString(ulong h, string? s)
    {
        unchecked
        {
            if (s != null)
                for (int i = 0; i < s.Length; i++)
                {
                    h ^= s[i];
                    h *= FnvPrime;
                }
            h ^= 0xFFUL;
            h *= FnvPrime;
            return h;
        }
    }

    private static ulong Avalanche(ulong x)
    {
        unchecked
        {
            x ^= x >> 33;
            x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33;
            x *= 0xc4ceb9fe1a85ec53UL;
            x ^= x >> 33;
            return x;
        }
    }
}
