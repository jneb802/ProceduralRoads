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
    /// <summary>Extra clearance added outside the road's half-width to protect the full travel corridor (0.5 m each side).</summary>
    public const float CorridorSafetyMarginMeters = 0.5f;

    /// <summary>Minimum vertical headroom above the highest road surface point for over-road arches.</summary>
    public const float MinArchHeadroomMeters = 4.0f;

    /// <summary>Maximum heading change over 12 m along a road section for an over-road arch site.</summary>
    public const float MaxArchHeadingChangeDegrees = 10f;

    /// <summary>Minimum distance from crossings, staircases, and forks for an over-road arch site.</summary>
    public const float MinArchStructureClearanceMeters = 20f;

    /// <summary>Sample stride along canonical road sections for candidate slot generation (metres).</summary>
    public const float SectionSlotStrideMeters = 16f;

    /// <summary>Approach corridor range along-road from a reached destination (15–120 m).</summary>
    public const float ApproachMinMeters = 15f;
    public const float ApproachMaxMeters = 120f;

    /// <summary>Maximum grade qualifying a stretch as a gentle rest landing pull-off.</summary>
    public const float RestLandingMaxGrade = 0.05f;

    /// <summary>Half-size of a Valheim zone (32 m) minus safety epsilon so footprints never cross a zone boundary in v1.</summary>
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
        public IReadOnlyList<ClutterBridgeJobInfo> UncompletedBridgeJobs { get; init; } = Array.Empty<ClutterBridgeJobInfo>();
        public IReadOnlyList<ClutterGroupPlan> ExistingReservations { get; init; } = Array.Empty<ClutterGroupPlan>();
        /// <summary>Interpolated finished ground sampler (x, z) -> y (NaN if unknown).</summary>
        public Func<float, float, float> FinishedGroundAt { get; init; } = (_, _) => float.NaN;
        /// <summary>Biome sampler (x, z) -> biome (always backed by <see cref="RoadBiome.At(WorldGenerator, Vector2)"/>).</summary>
        public Func<float, float, Heightmap.Biome> BiomeAt { get; init; } = (_, _) => Heightmap.Biome.None;
        /// <summary>Optional location-footprint block test (worldXZ, radius) -> true if inside any protected location footprint.</summary>
        public Func<Vector2, float, bool> OverlapsLocation { get; init; } = (_, _) => false;
        /// <summary>Optional spatial stair-piece query backed by <see cref="StairStructures.PiecesNear"/>.</summary>
        public Func<Vector2, float, bool>? HasNearbyStairPiece { get; init; }
        /// <summary>Optional planned-structure piece query backed by <see cref="StructurePlans.PlanFor"/> (piers, abutments, ramps).</summary>
        public Func<Vector2, float, bool>? HasNearbyStructurePiece { get; init; }
    }

    private readonly struct CandidateSlot
    {
        public readonly ClutterSlotType SlotType;
        public readonly Vector3 RoadCenter;
        public readonly Vector2 Tangent;
        public readonly float Grade;
        public readonly ulong SectionHash;
        public readonly int DistDm;
        public readonly RoadClutterIndex.DestinationTarget? Target;
        public readonly float TargetDistanceMeters;
        public readonly RoadClutterIndex.ForkCluster? Fork;
        public readonly string BridgeJobId;

        public CandidateSlot(
            ClutterSlotType slotType,
            Vector3 roadCenter,
            Vector2 tangent,
            float grade,
            ulong sectionHash,
            int distDm,
            RoadClutterIndex.DestinationTarget? target = null,
            float targetDistanceMeters = float.PositiveInfinity,
            RoadClutterIndex.ForkCluster? fork = null,
            string bridgeJobId = "")
        {
            SlotType = slotType;
            RoadCenter = roadCenter;
            Tangent = tangent;
            Grade = grade;
            SectionHash = sectionHash;
            DistDm = distDm;
            Target = target;
            TargetDistanceMeters = targetDistanceMeters;
            Fork = fork;
            BridgeJobId = bridgeJobId ?? "";
        }
    }

    /// <summary>
    /// Deterministically computes all clutter groups owned by <paramref name="targetZone"/> (docs/OWNERS.md).
    /// Evaluates candidates across <paramref name="targetZone"/> plus a symmetric border halo so adjacent zones always
    /// resolve conflicts identically regardless of generation order.
    /// </summary>
    public static List<ClutterGroupPlan> PlanZone(Vector2s targetZone, PlanContext ctx)
    {
        if (ctx == null || ctx.Index == null || !ctx.Config.IsActive || ctx.ActiveRules.Count == 0)
            return new List<ClutterGroupPlan>();

        // Determine border halo in zones covering the largest relevant spacing / budget window.
        float maxReach = ComputeMaxHaloReach(ctx.ActiveRules, ctx.Config);
        int haloZones = Mathf.Clamp(Mathf.CeilToInt(maxReach / RoadConstants.ZoneSize), 1, 3);

        List<RoadClutterIndex.RoadSection> nearSections = ctx.Index.GetSectionsNearZone(targetZone, haloZones);
        List<RoadClutterIndex.ForkCluster> nearForks = ctx.Index.GetForksNearZone(targetZone, haloZones);
        List<RoadClutterIndex.ThresholdAnchor> nearThresholds = ctx.Index.GetThresholdsNearZone(targetZone, haloZones);

        if (nearSections.Count == 0 && nearForks.Count == 0 && nearThresholds.Count == 0)
            return new List<ClutterGroupPlan>();

        // Gather all candidate slots within targetZone +/- halo.
        var slots = ExtractCandidateSlots(nearSections, nearForks, nearThresholds, ctx);
        if (slots.Count == 0) return new List<ClutterGroupPlan>();

        // Build statically valid candidate groups BEFORE ranking.
        var validCandidates = new List<ClutterGroupPlan>();
        foreach (CandidateSlot slot in slots)
        {
            ClutterGroupPlan? candidate = TryBuildCandidateForSlot(slot, nearSections, ctx);
            if (candidate != null)
                validCandidates.Add(candidate);
        }

        if (validCandidates.Count == 0)
            return new List<ClutterGroupPlan>();

        // Resolve conflicts symmetrically across the full halo, respecting existing reservations.
        List<ClutterGroupPlan> winners = ResolveConflicts(validCandidates, ctx.ExistingReservations, ctx.Config);

        // Only the owning zone emits each winning group.
        var owned = new List<ClutterGroupPlan>();
        for (int i = 0; i < winners.Count; i++)
        {
            if (winners[i].OwnerZone == targetZone)
                owned.Add(winners[i]);
        }
        return owned;
    }

    private static float ComputeMaxHaloReach(IReadOnlyList<ClutterRuleSpec> rules, RoadClutterConfig config)
    {
        float scale = config.SpacingScale;
        float max = 64f;
        for (int i = 0; i < rules.Count; i++)
        {
            ClutterSpacingSpec sp = rules[i].Spacing;
            float m = Mathf.Max(sp.Any, Mathf.Max(sp.Category, sp.Same)) * scale;
            if (m > max) max = m;
        }
        return Mathf.Min(max, 192f);
    }

    /// <summary>
    /// Full search radius (metres) across existing reservations required to enforce rule spacing, open-road density
    /// windows (180–420 m), and over-road arch spacing (550–1200 m) across distant zones.
    /// </summary>
    internal static float ComputeMaxReservationReach(IReadOnlyList<ClutterRuleSpec> rules, RoadClutterConfig config)
    {
        float scale = config.SpacingScale;
        float max = 64f;
        if (ManualRoadDraft.IsFinite(config.OpenRoadBudgetWindowMeters) && config.OpenRoadBudgetWindowMeters > max)
            max = config.OpenRoadBudgetWindowMeters;
        if (config.AllowArches && ManualRoadDraft.IsFinite(config.ArchSpacingMeters) && config.ArchSpacingMeters > max)
            max = config.ArchSpacingMeters;
        for (int i = 0; i < rules.Count; i++)
        {
            ClutterSpacingSpec sp = rules[i].Spacing;
            float m = Mathf.Max(sp.Any, Mathf.Max(sp.Category, sp.Same)) * scale;
            if (ManualRoadDraft.IsFinite(m) && m > max) max = m;
        }
        return max;
    }

    private static List<CandidateSlot> ExtractCandidateSlots(
        List<RoadClutterIndex.RoadSection> sections,
        List<RoadClutterIndex.ForkCluster> forks,
        List<RoadClutterIndex.ThresholdAnchor> thresholds,
        PlanContext ctx)
    {
        var slots = new List<CandidateSlot>();

        bool wantRoadside = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.Roadside);
        bool wantApproach = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.Approach);
        bool wantRest = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.RestLanding);
        bool wantArch = ctx.Config.AllowArches && HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.OverRoadArch);
        bool wantBorder = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BiomeBorder);
        bool wantSign = ctx.Config.AllowSigns && HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.Intersection);
        bool wantBridgeEntry = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BridgeEntry);
        bool wantBridgeJob = HasAnyRuleFor(ctx.ActiveRules, ClutterSlotType.BridgeJob);

        // 1. Intersection fork slots
        if (wantSign)
        {
            foreach (RoadClutterIndex.ForkCluster fork in forks)
            {
                if (fork.Branches.Count < 3) continue;
                int permittedBranches = 0;
                for (int i = 0; i < fork.Branches.Count; i++)
                    if (fork.Branches[i].NearestTarget != null && ManualRoadDraft.IsFinite(fork.Branches[i].DistanceMeters))
                        permittedBranches++;
                if (permittedBranches == 0) continue;

                Vector2 primaryDir = fork.Branches[0].Direction;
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

        // 3. Road-section slots (BiomeBorder, OverRoadArch, Approach, RestLanding, Roadside)
        if (wantRoadside || wantApproach || wantRest || wantArch || wantBorder)
        {
            foreach (RoadClutterIndex.RoadSection sec in sections)
            {
                if (sec.TotalLength < SectionSlotStrideMeters) continue;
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
                            slots.Add(new CandidateSlot(ClutterSlotType.BiomeBorder, center, tangent, grade, sec.CanonicalGeometryHash, distDm));
                    }

                    // Over-road arch candidate on straight gentle stretches >= 20 m from structures/forks
                    if (wantArch && d >= 8f && d <= sec.TotalLength - 8f && grade <= 0.12f)
                    {
                        if (HeadingChangeOver(sec, d, 12f) < MaxArchHeadingChangeDegrees
                            && IsClearOfStructuresForArch(center, ctx))
                        {
                            slots.Add(new CandidateSlot(ClutterSlotType.OverRoadArch, center, tangent, grade, sec.CanonicalGeometryHash, distDm));
                        }
                    }

                    // Approach slot near verified reached destination (15..120 m along road)
                    RoadClutterIndex.DestinationTarget? target = null;
                    float targetDist = float.PositiveInfinity;
                    bool inApproach = ctx.Index.TryGetNearestDestination(center, out target, out targetDist)
                        && target != null && targetDist >= ApproachMinMeters && targetDist <= ApproachMaxMeters;

                    if (inApproach && wantApproach)
                        slots.Add(new CandidateSlot(ClutterSlotType.Approach, center, tangent, grade, sec.CanonicalGeometryHash, distDm, target, targetDist));

                    // Gentle stretch scenic pull-off (RestLanding)
                    if (wantRest && grade <= RestLandingMaxGrade)
                    {
                        sec.SampleAt(Mathf.Max(0f, d - 3f), out _, out float g1);
                        sec.SampleAt(Mathf.Min(sec.TotalLength, d + 3f), out _, out float g2);
                        if (g1 <= RestLandingMaxGrade && g2 <= RestLandingMaxGrade)
                            slots.Add(new CandidateSlot(ClutterSlotType.RestLanding, center, tangent, grade, sec.CanonicalGeometryHash, distDm, target, targetDist));
                    }

                    // Plain roadside slot
                    if (wantRoadside && !inApproach)
                        slots.Add(new CandidateSlot(ClutterSlotType.Roadside, center, tangent, grade, sec.CanonicalGeometryHash, distDm, target, targetDist));
                }
            }
        }

        return slots;
    }

    private static ClutterGroupPlan? TryBuildCandidateForSlot(
        CandidateSlot slot,
        List<RoadClutterIndex.RoadSection> nearSections,
        PlanContext ctx)
    {
        Heightmap.Biome siteBiome = ctx.BiomeAt(slot.RoadCenter.x, slot.RoadCenter.z);

        // Filter eligible rules for this slot, biome, and hard RequiresTarget filter.
        var eligible = new List<(ClutterRuleSpec rule, float weight)>();
        float totalWeight = 0f;
        for (int i = 0; i < ctx.ActiveRules.Count; i++)
        {
            ClutterRuleSpec rule = ctx.ActiveRules[i];
            if (!rule.SupportsSlot(slot.SlotType)) continue;
            if (rule.Category == ClutterCategory.Arch && !ctx.Config.AllowArches) continue;
            if (rule.Category == ClutterCategory.Light && !ctx.Config.AllowLights) continue;
            if (rule.Category == ClutterCategory.Sign && !ctx.Config.AllowSigns) continue;
            if (rule.Biomes != Heightmap.Biome.None && siteBiome != Heightmap.Biome.None && (rule.Biomes & siteBiome) == 0)
                continue;
            if (slot.Grade > rule.Placement.MaxGrade) continue;
            if (!MatchesRequiresTarget(rule.RequiresTarget, slot.Target, slot.TargetDistanceMeters))
                continue;
            // BiomeBorder or Approach nominating an arch must also satisfy full OverRoadArch straightness/structure clearance.
            if (rule.Placement.Side == ClutterSideRule.SpanRoad)
            {
                if (!ctx.Config.AllowArches || !IsClearOfStructuresForArch(slot.RoadCenter, ctx))
                    continue;
            }

            float w = rule.Weight * ComputeAffinityMultiplier(rule.Affinity, slot.Target, slot.TargetDistanceMeters);
            if (w <= 0f) continue;
            eligible.Add((rule, w));
            totalWeight += w;
        }

        if (eligible.Count == 0 || totalWeight <= 0f) return null;

        // Deterministic side choice (left=-1, right=+1, or span=0).
        ulong baseSlotHash = ComputeSlotHash(ctx.WorldSeed, slot.SectionHash, slot.DistDm, 0, slot.SlotType);
        float ruleDraw = DrawUnit(baseSlotHash, "", "", "", "rule-select") * totalWeight;
        ClutterRuleSpec chosen = eligible[eligible.Count - 1].rule;
        float acc = 0f;
        for (int i = 0; i < eligible.Count; i++)
        {
            acc += eligible[i].weight;
            if (ruleDraw <= acc) { chosen = eligible[i].rule; break; }
        }

        // Selective sign gating: roughly 35% of ordinary forks, boosted to 70% for required-destination forks.
        if (slot.SlotType == ClutterSlotType.Intersection && chosen.Category == ClutterCategory.Sign)
        {
            float signChance = slot.Fork != null && slot.Fork.HasRequiredBranch ? 0.70f : 0.35f;
            if (DrawUnit(baseSlotHash, chosen.PackGuid, chosen.Id, "", "fork-select") > signChance)
                return null;
        }

        // Selective rest landing gating (~15% of verified rests).
        if (slot.SlotType == ClutterSlotType.RestLanding)
        {
            if (DrawUnit(baseSlotHash, chosen.PackGuid, chosen.Id, "", "rest-select") > 0.15f)
                return null;
        }

        int sideSign = ResolveSideSign(chosen.Placement.Side, slot, baseSlotHash, ctx);
        ulong slotHash = ComputeSlotHash(ctx.WorldSeed, slot.SectionHash, slot.DistDm, sideSign, slot.SlotType);

        // Compute anchor position relative to road edge.
        Vector2 tangent = slot.Tangent.sqrMagnitude > 0.0001f ? slot.Tangent.normalized : new Vector2(1f, 0f);
        Vector2 right = new(tangent.y, -tangent.x);
        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        float corridorHalf = roadHalf + CorridorSafetyMarginMeters;
        float edgeDist = corridorHalf + chosen.Placement.EdgeOffset;

        Vector2 anchor2D = chosen.Placement.Side == ClutterSideRule.SpanRoad
            ? new Vector2(slot.RoadCenter.x, slot.RoadCenter.z)
            : new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + right * (sideSign * edgeDist);

        // For intersections, nudge signpost slightly into the outer wedge between branches.
        if (slot.SlotType == ClutterSlotType.Intersection && slot.Fork != null)
        {
            Vector2 wedgeDir = ComputeOuterWedgeDirection(slot.Fork);
            if (wedgeDir.sqrMagnitude > 0.01f)
            {
                anchor2D = new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + wedgeDir.normalized * (corridorHalf + chosen.Placement.EdgeOffset);
                right = wedgeDir.normalized;
                tangent = new Vector2(-right.y, right.x);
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
            pieces);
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

        // Adjust wear profile based on surroundings (inhabited approach vs harsh wilderness).
        bool inhabitedApproach = slot.SlotType == ClutterSlotType.Approach && slot.TargetDistanceMeters <= 50f;
        bool harshBiome = RoadBiome.IsHarshWilderness(siteBiome);
        float minHp = inhabitedApproach ? Mathf.Max(rule.RuinProfile.MinHealth, 0.70f)
            : harshBiome ? Mathf.Min(rule.RuinProfile.MinHealth, 0.25f) : rule.RuinProfile.MinHealth;
        float maxHp = inhabitedApproach ? Mathf.Max(rule.RuinProfile.MaxHealth, 0.95f)
            : harshBiome ? Mathf.Min(rule.RuinProfile.MaxHealth, 0.60f) : rule.RuinProfile.MaxHealth;
        if (maxHp < minHp) maxHp = minHp;
        float tiltMax = inhabitedApproach ? Mathf.Min(rule.RuinProfile.TiltJitterDegrees, 2.5f)
            : harshBiome ? Mathf.Min(rule.RuinProfile.TiltJitterDegrees * 1.4f, 14f) : rule.RuinProfile.TiltJitterDegrees;
        float litChance = inhabitedApproach ? Mathf.Max(rule.RuinProfile.LitChance, 0.75f)
            : harshBiome ? Mathf.Min(rule.RuinProfile.LitChance, 0.10f) : rule.RuinProfile.LitChance;

        // For PairedBothSides, emit mirrored pairs on both shoulders.
        int[] sides = rule.Placement.Side == ClutterSideRule.PairedBothSides
            ? new[] { 1, -1 }
            : new[] { sideSign == 0 ? 1 : sideSign };

        float roadHalf = RoadConstants.RoadWidth * 0.5f;
        float pairEdgeDist = roadHalf + CorridorSafetyMarginMeters + rule.Placement.EdgeOffset;

        // Prepare verified fork sign arms (sorted by required then distance).
        List<RoadClutterIndex.ForkBranch>? signBranches = null;
        if (slot.SlotType == ClutterSlotType.Intersection && slot.Fork != null)
        {
            signBranches = new List<RoadClutterIndex.ForkBranch>();
            foreach (RoadClutterIndex.ForkBranch b in slot.Fork.Branches)
                if (b.NearestTarget != null && ManualRoadDraft.IsFinite(b.DistanceMeters))
                    signBranches.Add(b);
            signBranches.Sort((a, b) =>
            {
                int c = (b.NearestTarget!.Required ? 1 : 0).CompareTo(a.NearestTarget!.Required ? 1 : 0);
                if (c != 0) return c;
                return a.DistanceMeters.CompareTo(b.DistanceMeters);
            });
        }
        int signArmCursor = 0;

        foreach (int curSide in sides)
        {
            string sideSuffix = rule.Placement.Side == ClutterSideRule.PairedBothSides ? (curSide > 0 ? "_r" : "_l") : "";
            Vector2 sideAnchor2D = rule.Placement.Side == ClutterSideRule.PairedBothSides
                ? new Vector2(slot.RoadCenter.x, slot.RoadCenter.z) + right * (curSide * pairEdgeDist)
                : new Vector2(anchorPos.x, anchorPos.z);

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

                // Mirror Across offset for the opposite shoulder when not SpanRoad.
                float acrossOffset = rule.Placement.Side == ClutterSideRule.SpanRoad ? p.Across : p.Across * curSide;
                Vector2 world2D = sideAnchor2D + tangent * p.Along + right * acrossOffset;

                float pieceGroundY = p.Role == ClutterPieceRole.OverheadSpan
                    ? anchorPos.y
                    : ctx.FinishedGroundAt(world2D.x, world2D.y);
                if (!ManualRoadDraft.IsFinite(pieceGroundY))
                {
                    if (p.IsMandatory) return null;
                    continue;
                }

                float worldY = pieceGroundY + p.Y;
                float yaw = baseYaw + (curSide < 0 && rule.Placement.Side != ClutterSideRule.SpanRoad ? -p.Yaw : p.Yaw);
                float pitch = p.Pitch;
                float roll = p.Roll;
                string signText = "";

                if (p.Role == ClutterPieceRole.SignArm)
                {
                    if (signBranches == null || signArmCursor >= signBranches.Count)
                    {
                        if (p.IsMandatory) return null;
                        continue;
                    }
                    RoadClutterIndex.ForkBranch branch = signBranches[signArmCursor++];
                    yaw = Mathf.Atan2(branch.Direction.x, branch.Direction.y) * Mathf.Rad2Deg;
                    signText = FormatSignText(tangent, branch.Direction, branch.DistanceMeters);
                }
                else if (tiltMax > 0f && p.Role != ClutterPieceRole.OverheadSpan)
                {
                    pitch += (DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "pitch") * 2f - 1f) * tiltMax;
                    roll += (DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "roll") * 2f - 1f) * tiltMax;
                }

                float hpT = DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "hp");
                float health = Mathf.Clamp(Mathf.Lerp(minHp, maxHp, hpT), 0.10f, 1.0f);

                float initialFuel = 0f;
                if (RoadClutterCatalog.IsLightPrefab(p.Prefab) && ctx.Config.AllowLights)
                {
                    bool isLit = DrawUnit(slotHash, rule.PackGuid, rule.Id, pieceId, "lit") <= litChance;
                    initialFuel = isLit ? 6f : 0f;
                }

                float pieceRadius = RoadClutterCatalog.PieceFootprintRadius(p);
                string pieceKey = $"{groupId}:{pieceId}";
                result.Add(new ClutterPiecePlan(
                    pieceKey,
                    pieceId,
                    p.Prefab,
                    p.Role,
                    new Vector3(world2D.x, worldY, world2D.y),
                    NormalizeAngle(yaw),
                    pitch,
                    roll,
                    health,
                    initialFuel,
                    signText,
                    pieceRadius));
            }
        }

        // Deterministic optional vine ornament when RuinProfile.VineChance > 0 and Vines prefab is available.
        if (result.Count > 0 && rule.RuinProfile.VineChance > 0f && RoadClutterCatalog.PrefabExistsInScene("Vines"))
        {
            ClutterPiecePlan? hostProp = null;
            for (int i = 0; i < result.Count; i++)
            {
                if (result[i].Role == ClutterPieceRole.Prop)
                {
                    hostProp = result[i];
                    break;
                }
            }
            if (hostProp != null && DrawUnit(slotHash, rule.PackGuid, rule.Id, "vine", "vine") <= rule.RuinProfile.VineChance)
            {
                float vineYaw = NormalizeAngle(hostProp.YawDegrees + (DrawUnit(slotHash, rule.PackGuid, rule.Id, "vine", "yaw") * 360f));
                result.Add(new ClutterPiecePlan(
                    $"{groupId}:vine",
                    "vine",
                    "Vines",
                    ClutterPieceRole.Prop,
                    new Vector3(hostProp.Position.x, hostProp.Position.y + 0.15f, hostProp.Position.z),
                    vineYaw,
                    0f,
                    0f,
                    1f,
                    0f,
                    "",
                    0.30f));
            }
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// Safe, localization-neutral directional sign text using simple arrows and rounded walk distances.
    /// Never reveals trader names, Hildir locations, or player-specific port discovery state.
    /// </summary>
    public static string FormatSignText(Vector2 roadForward, Vector2 branchDir, float walkDistanceMeters)
    {
        if (!ManualRoadDraft.IsFinite(walkDistanceMeters) || walkDistanceMeters <= 0f)
            return "";
        int rounded = Mathf.Max(10, (int)(Math.Round(walkDistanceMeters / 10.0, MidpointRounding.AwayFromZero) * 10));
        float cross = roadForward.x * branchDir.y - roadForward.y * branchDir.x;
        float dot = Vector2.Dot(roadForward, branchDir);
        string arrow = dot > 0.707f ? "↑" : (cross > 0f ? "←" : "→");
        return $"{arrow} {rounded} m";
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
                if (Mathf.Abs(g - anchorPos.y) > rule.Placement.MaxGroundStep)
                    return false;

                // Protect the full travel corridor of ALL nearby roads (bends, junctions, parallel roads).
                float minDistToRoad = DistanceToNearestRoad(p2, nearSections);
                if (minDistToRoad < corridorHalf + piece.Radius)
                    return false;
            }
            else
            {
                // OverheadSpan pieces must satisfy full vertical headroom clearance over the highest corridor point!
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
            float structPad = slot.SlotType == ClutterSlotType.BridgeEntry ? 1.25f : 2.5f;
            if (ctx.HasNearbyStructurePiece != null && ctx.HasNearbyStructurePiece(p2, piece.Radius + structPad))
                return false;

            // Uncompleted BridgeJob build corridor exclusion (delegates to RoadBridgeJobsApi when present).
            if (RoadClutterBridgeJobs.IsPointInUncompletedJobCorridor(piece.Position, piece.Radius, ctx.UncompletedBridgeJobs))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Deterministic conflict resolution across a zone + border halo (docs/OWNERS.md).
    /// Sorts by <c>(Priority desc, SlotHash asc)</c> and enforces the stricter of the two rules' spacing requirements,
    /// open-road rolling density budgets, and arch spacing, while respecting already-persisted reservations.
    /// </summary>
    public static List<ClutterGroupPlan> ResolveConflicts(
        IReadOnlyList<ClutterGroupPlan> candidates,
        IReadOnlyList<ClutterGroupPlan> existingReservations,
        RoadClutterConfig config)
    {
        var ordered = new List<ClutterGroupPlan>(candidates);
        ordered.Sort(CompareRank);

        var accepted = new List<ClutterGroupPlan>();
        var allActive = new List<ClutterGroupPlan>();
        if (existingReservations != null)
        {
            for (int i = 0; i < existingReservations.Count; i++)
                if (!existingReservations[i].Retired)
                    allActive.Add(existingReservations[i]);
        }

        float scale = config.SpacingScale;
        float openRoadWindow = config.OpenRoadBudgetWindowMeters;
        float archMinSpacing = config.ArchSpacingMeters;

        for (int i = 0; i < ordered.Count; i++)
        {
            ClutterGroupPlan c = ordered[i];
            if (ConflictsWithAny(c, allActive, scale, openRoadWindow, archMinSpacing))
                continue;
            accepted.Add(c);
            allActive.Add(c);
        }

        return accepted;
    }

    private static bool ConflictsWithAny(
        ClutterGroupPlan candidate,
        List<ClutterGroupPlan> kept,
        float spacingScale,
        float openRoadWindow,
        float archMinSpacing)
    {
        Vector2 cPos = candidate.Anchor2D;
        for (int i = 0; i < kept.Count; i++)
        {
            ClutterGroupPlan other = kept[i];
            float dist = Vector2.Distance(cPos, other.Anchor2D);

            // Physical footprint overlap check (never overlap two groups).
            if (dist < candidate.FootprintRadius + other.FootprintRadius + 0.5f)
                return true;

            // Stricter of the two spacing requirements.
            float minDist = Mathf.Max(candidate.AnySpacing, other.AnySpacing) * spacingScale;
            if (candidate.Category == other.Category)
            {
                float catDist = Mathf.Max(candidate.CategorySpacing, other.CategorySpacing) * spacingScale;
                if (catDist > minDist) minDist = catDist;
            }
            if (string.Equals(candidate.PackGuid, other.PackGuid, StringComparison.Ordinal)
                && string.Equals(candidate.RuleId, other.RuleId, StringComparison.Ordinal))
            {
                float sameDist = Mathf.Max(candidate.SameSpacing, other.SameSpacing) * spacingScale;
                if (sameDist > minDist) minDist = sameDist;
            }
            if (candidate.SlotType == ClutterSlotType.Roadside && other.SlotType == ClutterSlotType.Roadside)
            {
                if (openRoadWindow > minDist) minDist = openRoadWindow;
            }
            if (candidate.Category == ClutterCategory.Arch && other.Category == ClutterCategory.Arch)
            {
                if (archMinSpacing > minDist) minDist = archMinSpacing;
            }

            if (dist < minDist)
                return true;
        }
        return false;
    }

    private static int CompareRank(ClutterGroupPlan a, ClutterGroupPlan b)
    {
        int c = b.Priority.CompareTo(a.Priority);
        if (c != 0) return c;
        c = a.SlotHash.CompareTo(b.SlotHash);
        if (c != 0) return c;
        return string.CompareOrdinal(a.GroupId, b.GroupId);
    }

    private static float DistanceToNearestRoad(Vector2 point, IReadOnlyList<RoadClutterIndex.RoadSection> sections)
    {
        float bestSq = float.PositiveInfinity;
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
                float dSq = PointToSegmentDistanceSq(point, a, b);
                if (dSq < bestSq) bestSq = dSq;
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
            float halfW = Mathf.Max(RoadConstants.RoadWidth, c.Width) * 0.5f + basePad + viaductExtra + radius;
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

    private static bool OverlapsStaircaseEnvelope(Vector2 p, float radius, ClutterSlotType slotType, PlanContext ctx)
    {
        float pad = slotType == ClutterSlotType.BridgeEntry ? 1.5f : 3.5f;
        float reach = pad + radius;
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
        var angles = new List<float>(fork.Branches.Count);
        for (int i = 0; i < fork.Branches.Count; i++)
            angles.Add(Mathf.Atan2(fork.Branches[i].Direction.y, fork.Branches[i].Direction.x));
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

    private static bool MatchesRequiresTarget(string requiresTarget, RoadClutterIndex.DestinationTarget? target, float dist)
    {
        if (string.IsNullOrEmpty(requiresTarget)) return true;
        if (target == null || !ManualRoadDraft.IsFinite(dist) || dist > ApproachMaxMeters) return false;
        if (string.Equals(requiresTarget, "Port", StringComparison.OrdinalIgnoreCase)) return target.IsPort;
        if (string.Equals(requiresTarget, "Required", StringComparison.OrdinalIgnoreCase)) return target.Required;
        return string.Equals(requiresTarget, target.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(requiresTarget, target.Group, StringComparison.OrdinalIgnoreCase);
    }

    private static float ComputeAffinityMultiplier(ClutterAffinitySpec? affinity, RoadClutterIndex.DestinationTarget? target, float dist)
    {
        if (affinity == null) return 1f;
        if (target == null || !ManualRoadDraft.IsFinite(dist) || dist > affinity.Radius)
            return affinity.FarWeight;

        bool matched = false;
        if (affinity.RequiredOnly && target.Required) matched = true;
        if (!matched && !string.IsNullOrEmpty(affinity.LocationGroup)
            && string.Equals(affinity.LocationGroup, target.Group, StringComparison.OrdinalIgnoreCase))
            matched = true;
        if (!matched && affinity.LocationNames != null)
        {
            for (int i = 0; i < affinity.LocationNames.Count; i++)
                if (string.Equals(affinity.LocationNames[i], target.Name, StringComparison.OrdinalIgnoreCase))
                { matched = true; break; }
        }
        if (!matched) return affinity.FarWeight;

        float t = Mathf.Clamp01(dist / Mathf.Max(1f, affinity.Radius));
        return Mathf.Lerp(affinity.NearWeight, affinity.FarWeight, t);
    }

    private static bool HasAnyRuleFor(IReadOnlyList<ClutterRuleSpec> rules, ClutterSlotType slotType)
    {
        for (int i = 0; i < rules.Count; i++)
            if (rules[i].SupportsSlot(slotType)) return true;
        return false;
    }

    private static float PointToSegmentDistanceSq(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 0.00001f) return (p - a).sqrMagnitude;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        Vector2 closest = a + ab * t;
        return (p - closest).sqrMagnitude;
    }

    private static float NormalizeAngle(float deg) => ((deg % 360f) + 360f) % 360f;

    // ---- Deterministic FNV-1a 64-bit hashing & draws (never uses string.GetHashCode or UnityEngine.Random) ----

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
