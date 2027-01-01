using System;
using System.Collections.Generic;
using static ProceduralRoads.ParametricBridgeKits;
using static ProceduralRoads.BridgeKits.BridgeKitHelpers;

namespace ProceduralRoads.BridgeKits;

/// <summary>
/// The order every built-in kit lays its crossing in, one owner for all of them: a kit is its pieces and its numbers
/// (the hooks it gives), never a copy of the order. A level crossing (<see cref="Segmented"/>): its segments either side of
/// an open ship gap (<see cref="ComputeSegments"/>), each segment's piers (<see cref="PlanSegmentPiers"/>) and then its
/// 2 m deck bays. A high arch (<see cref="HighArchKit"/>): its piers, its level bank bays, its two stair ramps, its crown
/// and the crown's ends, or its split fallback where the arch cannot be planned. A weathered crossing then drops the
/// ornaments the support rule reads as too weak (<see cref="Finish"/>); a crossing tried at several pier spacings keeps
/// the first that holds (<see cref="BestBaySpacing"/>).
/// </summary>
internal static class BridgeKitLayouts
{
    /// <summary>The least support share a weathered crossing's railings and ornaments keep (<see cref="PruneFailingOrnaments"/>).</summary>
    public const float WeatheredOrnamentShare = 1.12f;

    /// <summary>The least support share a crossing tried at several pier spacings keeps its railings and ornaments at
    /// (<see cref="BestBaySpacing"/>); a spacing is taken once every piece holds <see cref="DvergrViaduct.HoldMargin"/>.</summary>
    public const float BaySearchOrnamentShare = 1.15f;

    /// <summary>A deck bay's length along the crossing: one 2 m floor, laid at its middle.</summary>
    public const float BayLength = 2f;

    /// <summary>A pier of a level crossing: its segment, the segment's piers, its index among them and how many segments
    /// the crossing has.</summary>
    public readonly struct PierSite
    {
        public readonly Segment Seg;
        public readonly List<float> Piers;
        public readonly int Index;
        public readonly int SegmentCount;

        public PierSite(in Segment seg, List<float> piers, int index, int segmentCount)
        {
            Seg = seg;
            Piers = piers;
            Index = index;
            SegmentCount = segmentCount;
        }

        /// <summary>Its place along the crossing.</summary>
        public float U => Piers[Index];

        /// <summary>The segment's first or last pier where that end is an open ship gap's edge.</summary>
        public bool IsGapFlank => (Seg.NearEndIsGapEdge && Index == 0) || (Seg.FarEndIsGapEdge && Index == Piers.Count - 1);

        /// <summary>The segment's first or last pier where that end is a bank.</summary>
        public bool IsEntry => (!Seg.NearEndIsGapEdge && Index == 0) || (!Seg.FarEndIsGapEdge && Index == Piers.Count - 1);

        /// <summary>The segment's middle pier.</summary>
        public bool IsMiddle => Index == Piers.Count / 2;

        /// <summary>The middle pier of a crossing with no ship way and one segment of four piers or more: where a kit
        /// stands its middle tower.</summary>
        public bool IsMidTower(in CrossingParams p) =>
            !p.OpenGap && !p.HasUnderDeckShipWay && SegmentCount == 1 && Piers.Count >= 4 && IsMiddle;

        /// <summary>Whether the next pier stands <paramref name="minGap"/> or more further along (room to spring an arch).</summary>
        public bool HasBayAfter(float minGap) => Index + 1 < Piers.Count && Piers[Index + 1] - U >= minGap;

        /// <summary>Whether the pier before stands <paramref name="minGap"/> or more back (room to spring an arch).</summary>
        public bool HasBayBefore(float minGap) => Index > 0 && U - Piers[Index - 1] >= minGap;

        /// <summary>Where its transverse cap lies: inset from a bank end (<see cref="InsetEndCapU(float, in Segment, float)"/>).</summary>
        public float CapU => InsetEndCapU(U, Seg);
    }

    /// <summary>Lays one pier of a level crossing and what stands on it.</summary>
    public delegate void PierLayer(List<BridgePieceSpec> list, in CrossingParams p, in PierSite site, Func<float, float, float> groundAtUV);

    /// <summary>Lays one deck bay of a level crossing at <paramref name="u"/>, its middle.</summary>
    public delegate void BayLayer(List<BridgePieceSpec> list, in CrossingParams p, float u);

    /// <summary>A level crossing: for each segment, its piers (<paramref name="pier"/>) and then its bays
    /// (<paramref name="bay"/>), weathered as <see cref="Finish"/> says. Nothing where no segment fits.</summary>
    public static IReadOnlyList<BridgePieceSpec> Segmented(
        in BridgeKitContext ctx, in CrossingParams p, Func<float, float, float> groundAtUV,
        float flankTopOverDeck, float flankHalfU, float maxBay, float? pierHalfU, PierLayer pier, BayLayer bay)
    {
        List<Segment> segs = ComputeSegments(p, flankTopOverDeck, flankHalfU);
        if (segs.Count == 0) return Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>();
        for (int s = 0; s < segs.Count; s++)
        {
            Segment seg = segs[s];
            List<float> piers = pierHalfU is float half ? PlanSegmentPiers(seg, p, maxBay, half) : PlanSegmentPiers(seg, p, maxBay);
            for (int i = 0; i < piers.Count; i++)
                pier(list, p, new PierSite(seg, piers, i, segs.Count), groundAtUV);
            for (float u = seg.StartU + BayLength * 0.5f; u < seg.EndU; u += BayLength)
                bay(list, p, u);
        }
        return Finish(list, ctx, p, groundAtUV);
    }

    /// <summary>A crossing as laid: a weathered one without the railings and ornaments its support reading holds under
    /// <see cref="WeatheredOrnamentShare"/>.</summary>
    public static List<BridgePieceSpec> Finish(List<BridgePieceSpec> list, in BridgeKitContext ctx, in CrossingParams p, Func<float, float, float> groundAtUV)
    {
        if (p.Weathered)
            PruneFailingOrnaments(list, ctx, groundAtUV, WeatheredOrnamentShare, out _);
        return list;
    }

    /// <summary>A crossing tried at each pier spacing of <paramref name="bays"/> in turn (<paramref name="build"/>): the
    /// first whose every piece holds <see cref="DvergrViaduct.HoldMargin"/> once its weak ornaments are dropped
    /// (<see cref="BaySearchOrnamentShare"/>), else the one whose weakest piece holds most.</summary>
    public static IReadOnlyList<BridgePieceSpec> BestBaySpacing(
        in BridgeKitContext ctx, Func<float, float, float> groundAtUV, float[] bays, Func<float, List<BridgePieceSpec>> build)
    {
        List<BridgePieceSpec>? best = null;
        float bestMinShare = -1f;
        for (int b = 0; b < bays.Length; b++)
        {
            List<BridgePieceSpec> candidate = build(bays[b]);
            if (candidate.Count == 0) continue;

            bool ok = PruneFailingOrnaments(candidate, ctx, groundAtUV, BaySearchOrnamentShare, out float minShare);
            if (ok && (float.IsPositiveInfinity(minShare) || minShare >= DvergrViaduct.HoldMargin))
                return candidate;

            float score = float.IsNaN(minShare) || float.IsPositiveInfinity(minShare) ? 0f : minShare;
            if (best == null || score > bestMinShare)
            {
                best = candidate;
                bestMinShare = score;
            }
        }
        return best ?? (IReadOnlyList<BridgePieceSpec>)Array.Empty<BridgePieceSpec>();
    }
    /// <summary>Whether a high arch's pier at <paramref name="pu"/> stands on one of its two stair ramps.</summary>
    public static bool OnRamp(in HighArchPlan plan, float pu) =>
        pu > plan.NearRampStart + 0.1f && pu < plan.NearRampEnd - 0.1f
        || pu > plan.FarRampStart + 0.1f && pu < plan.FarRampEnd - 0.1f;

    /// <summary>Lays one sub-pier of a high arch over a ship way at <paramref name="hu"/>, whose walk stands at
    /// <paramref name="subSurfY"/>, on a ramp or not.</summary>
    public delegate void SubPierLayer(List<BridgePieceSpec> list, float hu, float subSurfY, bool subOnRamp, float hSub, float deckH,
        Func<float, float, float> groundAtUV);

    /// <summary>A high arch's sub-piers over a ship way: the two places <see cref="SubPierOffset"/> either side of the
    /// arch's centre, between its flank towers, clear of the under-deck pier keep-out (<paramref name="keepOutHalf"/>)
    /// and of every ship band (<see cref="TryCheckShipClearance"/>); none without a ship way.</summary>
    public static void LaySubPiers(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan, float keepOutHalf, int tag,
        Func<float, float, float> groundAtUV, SubPierLayer lay)
    {
        if (!(p.OpenGap || p.HasUnderDeckShipWay)) return;
        float shipCentre = p.ShipWayCentre >= 0f ? p.ShipWayCentre : plan.Centre;
        foreach (float hu in new[] { plan.Centre - SubPierOffset, plan.Centre + SubPierOffset })
        {
            bool clearOfUnderDeck = !p.HasUnderDeckShipWay || !p.InUnderDeckPierKeepOut(hu, keepOutHalf);
            if (hu > plan.LeftFlank + 0.5f && hu < plan.RightFlank - 0.5f && clearOfUnderDeck)
            {
                float subSurfY = plan.SurfaceAt(hu);
                if (!TryCheckShipClearance(hu - 0.35f, hu + 0.35f, 0f, subSurfY - plan.WaterLevel, shipCentre))
                    continue;
                bool subOnRamp = hu < plan.NearRampEnd - 0.1f || hu > plan.FarRampStart + 0.1f;
                lay(list, hu, subSurfY, subOnRamp, PieceHealth(p, hu, 0f, subSurfY, tag), plan.DeckH, groundAtUV);
            }
        }
    }

    /// <summary>How far either side of a high arch's centre its sub-piers over a ship way stand.</summary>
    public const float SubPierOffset = 8f;

    /// <summary>A wood-iron sub-pier (the Mistlands' and the Mountain's): three pole stacks to the ground under two
    /// cross beams, the beams and outer poles tucked up where it stands on a ramp.</summary>
    public static void WoodIronSubPier(List<BridgePieceSpec> list, float hu, float subSurfY, bool subOnRamp, float hSub, float deckH,
        Func<float, float, float> groundAtUV)
    {
        float subCapY = subOnRamp ? subSurfY - 0.20f : subSurfY - 1.0f;
        float subOuterPole = subOnRamp ? subSurfY - 1.15f : subSurfY - 1.0f;
        float gL = SampleMinGround(groundAtUV, hu, -1.75f, 0.6f, 0.6f, deckH - 6f);
        float gC = SampleMinGround(groundAtUV, hu, 0.0f, 0.6f, 0.6f, deckH - 6f);
        float gR = SampleMinGround(groundAtUV, hu, 1.75f, 0.6f, 0.6f, deckH - 6f);
        AddWoodIronPoleStack(list, hu, -1.75f, subOuterPole, gL, hSub);
        AddWoodIronPoleStack(list, hu, 0.0f, subSurfY - 1.15f, gC, hSub);
        AddWoodIronPoleStack(list, hu, 1.75f, subOuterPole, gR, hSub);
        list.Add(Piece("woodiron_beam", hu, -1.0f, subCapY, 0f, RoleBeam, hSub));
        list.Add(Piece("woodiron_beam", hu, 1.0f, subCapY, 0f, RoleBeam, hSub));
    }
}

/// <summary>
/// A high-arch kit: the order of <see cref="BridgeKitLayouts"/> for a continuous arch over the ship lanes
/// (<see cref="TryComputeHighArchPlan"/>), or for its split fallback where the arch cannot be planned; a kit gives its
/// pieces through the hooks and its numbers through the properties. Each part's weathering reads its own tag off
/// <see cref="Tag"/>. Stateless: one instance per kit, solved from any thread.
/// </summary>
internal abstract class HighArchKit
{
    /// <summary>The kit's weathering tags' base: each part adds its own offset.</summary>
    protected abstract int Tag { get; }
    /// <summary>The flank half-width the arch is planned with; null for the plan's own.</summary>
    protected virtual float? PlanFlankHalfU => null;
    /// <summary>The stair piece every ramp step lays, two abreast.</summary>
    protected abstract string StepPrefab { get; }
    /// <summary>Where across the deck its bank posts stand (their weathering reads it).</summary>
    protected abstract float BankRailV { get; }
    /// <summary>Where across the deck its crown-end posts stand (their weathering reads it).</summary>
    protected virtual float CrownEndV => BankRailV;
    /// <summary>The split fallback's tower height over the deck and half-width (<see cref="ComputeSegments"/>).</summary>
    protected abstract float SplitFlankTopOverDeck { get; }
    protected abstract float SplitFlankHalfU { get; }
    /// <summary>The split fallback's pier half-width (<see cref="PlanSegmentPiers"/>); null for its own.</summary>
    protected virtual float? SplitPierHalfU => null;

    /// <summary>A pier and its footing, its walk at <paramref name="surfY"/>.</summary>
    protected abstract void Pier(List<BridgePieceSpec> list, float pu, float surfY, float capU, bool onRamp,
        Func<float, float, float> groundAtUV, float deckH, float hPier);
    /// <summary>The arches a pier of the continuous arch springs along the crossing.</summary>
    protected virtual void Springs(List<BridgePieceSpec> list, in HighArchPlan plan, int pierIndex, float pu, float surfY, float hPier) { }
    /// <summary>A flank tower standing at <paramref name="y"/>.</summary>
    protected abstract void Tower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float y, int pierIndex);
    /// <summary>A flank tower of the continuous arch (its own footing, then <see cref="Tower"/>).</summary>
    protected virtual void ArchTower(List<BridgePieceSpec> list, in CrossingParams p, float pu, float surfY, float deckH, float hPier,
        int pierIndex, Func<float, float, float> groundAtUV) => Tower(list, p, pu, surfY, pierIndex);
    /// <summary>A bank end's gate.</summary>
    protected abstract void Gate(List<BridgePieceSpec> list, in CrossingParams p, float pu, float deckH, int pierIndex);
    /// <summary>A bank end's posts where no gate stands.</summary>
    protected abstract void BankRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier);
    /// <summary>The split fallback's posts where no gate or tower stands.</summary>
    protected virtual void SplitRail(List<BridgePieceSpec> list, float pu, float deckH, float hPier) => BankRail(list, pu, deckH, hPier);
    /// <summary>A deck bay at <paramref name="y"/>: on the crown, tied across and railed whatever the side rail keep-out.</summary>
    protected abstract void Bay(List<BridgePieceSpec> list, in CrossingParams p, float u, float y, float h, bool crown);
    /// <summary>The <paramref name="bayIndex"/>th crown bay.</summary>
    protected virtual void CrownBay(List<BridgePieceSpec> list, in CrossingParams p, float u, float topY, float h, int bayIndex) =>
        Bay(list, p, u, topY, h, crown: true);
    /// <summary>The spine under the <paramref name="k"/>th ramp step.</summary>
    protected abstract void Spine(List<BridgePieceSpec> list, float uStep, float stepY, bool isNear, float h, int k);
    /// <summary>The rail beside the <paramref name="k"/>th ramp step.</summary>
    protected abstract void RampRail(List<BridgePieceSpec> list, in CrossingParams p, float uStep, float stepY, bool isNear, int k, float h, int tag);
    /// <summary>What stands on the crown before its bays.</summary>
    protected virtual void BeforeCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan) { }
    /// <summary>What stands under and beside the crown after its bays.</summary>
    protected virtual void AfterCrown(List<BridgePieceSpec> list, in CrossingParams p, in HighArchPlan plan, Func<float, float, float> groundAtUV) { }
    /// <summary>A crown end's posts and lights, where no flank tower stands.</summary>
    protected virtual void CrownEnd(List<BridgePieceSpec> list, float cu, float topY, float h) { }

    public IReadOnlyList<BridgePieceSpec> Solve(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        var p = new CrossingParams(ctx);
        bool planned = PlanFlankHalfU is float flankHalfU
            ? TryComputeHighArchPlan(p, groundAtUV, out HighArchPlan plan, out bool needsSplitFallback, flankHalfU: flankHalfU)
            : TryComputeHighArchPlan(p, groundAtUV, out plan, out needsSplitFallback);
        if (!planned)
            return needsSplitFallback
                ? BridgeKitLayouts.Segmented(ctx, p, groundAtUV, SplitFlankTopOverDeck, SplitFlankHalfU, maxBay: 6f, SplitPierHalfU, SplitPier, SplitBay)
                : Array.Empty<BridgePieceSpec>();

        var list = new List<BridgePieceSpec>();
        float deckH = plan.DeckH;
        float topY = plan.TopY;
        const float halfBay = BridgeKitLayouts.BayLength * 0.5f;

        for (int i = 0; i < plan.Piers.Count; i++)
        {
            float pu = plan.Piers[i];
            float surfY = plan.SurfaceAt(pu);
            float hPier = PieceHealth(p, pu, 0f, surfY, Tag + 1);
            Pier(list, pu, surfY, InsetEndCapU(pu, plan.Length), BridgeKitLayouts.OnRamp(plan, pu), groundAtUV, deckH, hPier);
            Springs(list, plan, i, pu, surfY, hPier);

            if (plan.IsFlankTower(pu))
                ArchTower(list, p, pu, surfY, deckH, hPier, i, groundAtUV);
            else if (plan.IsBankEnd(pu) && !p.BlockedForOverheadGate(pu))
                Gate(list, p, pu, deckH, i);
            else if (plan.IsBankEnd(pu) && !p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, BankRailV, Tag + 5, WeatheredKeepStandard))
                BankRail(list, pu, deckH, hPier);
        }

        for (float u = halfBay; u < plan.NearRampStart; u += BridgeKitLayouts.BayLength)
            Bay(list, p, u, deckH, PieceHealth(p, u, 0f, deckH, Tag + 11), crown: false);
        for (float u = plan.FarRampEnd + halfBay; u < plan.Length; u += BridgeKitLayouts.BayLength)
            Bay(list, p, u, deckH, PieceHealth(p, u, 0f, deckH, Tag + 11), crown: false);

        for (int k = 0; k < plan.Steps; k++)
        {
            float stepY = deckH + k;
            float uNear = plan.NearRampStart + halfBay + BridgeKitLayouts.BayLength * k;
            float uFar = plan.FarRampEnd - halfBay - BridgeKitLayouts.BayLength * k;
            float hNear = PieceHealth(p, uNear, 0f, stepY, Tag + 21);
            float hFar = PieceHealth(p, uFar, 0f, stepY, Tag + 22);

            Spine(list, uNear, stepY, isNear: true, hNear, k);
            Spine(list, uFar, stepY, isNear: false, hFar, k);

            list.Add(Piece(StepPrefab, uNear, -1.0f, stepY, 180f, RoleDeck, hNear));
            list.Add(Piece(StepPrefab, uNear, 1.0f, stepY, 180f, RoleDeck, hNear));
            list.Add(Piece(StepPrefab, uFar, -1.0f, stepY, 0f, RoleDeck, hFar));
            list.Add(Piece(StepPrefab, uFar, 1.0f, stepY, 0f, RoleDeck, hFar));

            RampRail(list, p, uNear, stepY, isNear: true, k, hNear, Tag + 23);
            RampRail(list, p, uFar, stepY, isNear: false, k, hFar, Tag + 25);
        }

        BeforeCrown(list, p, plan);
        int crownBay = 0;
        for (float u = plan.NearRampEnd + halfBay; u < plan.FarRampStart; u += BridgeKitLayouts.BayLength)
            CrownBay(list, p, u, topY, PieceHealth(p, u, 0f, topY, Tag + 31), crownBay++);
        AfterCrown(list, p, plan, groundAtUV);

        foreach (float cu in new[] { plan.NearRampEnd, plan.FarRampStart })
        {
            if (plan.IsFlankTower(cu)) continue;
            float hC = PieceHealth(p, cu, 0f, topY, Tag + 35);
            if (SurvivesWeathered(p, cu, CrownEndV, Tag + 36, WeatheredKeepStandard))
                CrownEnd(list, cu, topY, hC);
        }

        return BridgeKitLayouts.Finish(list, ctx, p, groundAtUV);
    }

    private void SplitPier(List<BridgePieceSpec> list, in CrossingParams p, in BridgeKitLayouts.PierSite site, Func<float, float, float> groundAtUV)
    {
        float pu = site.U;
        float deckH = p.DeckH;
        float hPier = PieceHealth(p, pu, 0f, deckH, Tag + 61);
        Pier(list, pu, deckH, site.CapU, onRamp: false, groundAtUV, deckH, hPier);

        if (site.IsGapFlank)
            Tower(list, p, pu, deckH, site.Index);
        else if (site.IsEntry && !p.BlockedForOverheadGate(pu))
            Gate(list, p, pu, deckH, site.Index);
        else if (!p.BlockedForSideRail(pu) && SurvivesWeathered(p, pu, BankRailV, Tag + 62, WeatheredKeepStandard))
            SplitRail(list, pu, deckH, hPier);
    }

    private void SplitBay(List<BridgePieceSpec> list, in CrossingParams p, float u) =>
        Bay(list, p, u, p.DeckH, PieceHealth(p, u, 0f, p.DeckH, Tag + 71), crown: false);
}
