using UnityEngine;

namespace ProceduralRoads.Tests;

/// <summary>
/// Estimate formulas for the wooden column and the stone bay factors. Only the tests read them (BridgeSupportTests,
/// StoneBridgeTests: they pin game measurements and the support rule's reading of laid bridges); the mod's kit choice reads the
/// measured limits and the support rule itself, so the formulas live here, not in BridgeSupport.
/// </summary>
internal static class BridgeSupportEstimates
{
    /// <summary>Estimate input (confirmed in game to four figures, 0.7376 against 0.7375). What one pole keeps of the support of the pole directly
    /// beneath it. Directly beneath means the support point is straight down,
    /// so the angle lerp lands on its vertical loss exactly and no
    /// collider geometry enters into it.</summary>
    public static float ColumnStepFactor(float segment) =>
        1f - SupportGraph.Wood.VerticalLoss * (segment + SupportGraph.DistanceMargin);

    /// <summary>Estimate: an isolated column, which under-reads a bridge's lattice (MeasuredCeiling). Support at the top of a column of <paramref name="poles"/>
    /// poles whose foot is buried. One pole is the buried foot itself.</summary>
    public static float ColumnSupport(int poles, float segment)
    {
        if (poles <= 1) return SupportGraph.Wood.Max;
        return SupportGraph.Wood.Max * Mathf.Pow(ColumnStepFactor(segment), poles - 1);
    }

    /// <summary>Estimate, as ColumnSupport. How many poles a column can carry before its top pole is
    /// below SupportGraph.Wood Min and falls. Exact: it is the largest
    /// <c>n</c> with <c>100 * f^(n-1) &gt;= 10</c>.</summary>
    public static int MaxPoles(float segment)
    {
        float f = ColumnStepFactor(segment);
        if (f <= 0f || f >= 1f) return int.MaxValue;
        // Guard the boundary against float error rather than trusting Log.
        int n = 1;
        while (ColumnSupport(n + 1, segment) >= SupportGraph.Wood.Min) n++;
        return n;
    }

    /// <summary>
    /// A top course block over a 6 m opening's open bay (BridgeLayout.StoneBay.Open): half on an arch's
    /// crown, half over the open bay, its centre over the crown's end, a metre along and a metre up from the arch's origin and
    /// half a metre across (sqrt 2.25 m). Its support point is straight down on the crown's flat top (the arch's top collider
    /// runs its whole 2 m), so it keeps StoneStepFactor of that distance: 0.8 of the arch, more than the
    /// railing over a crown keeps (BridgeSupport.StoneOnArchFactor then BridgeSupport.StoneRailOnRailFactor), so the open bay
    /// leaves BridgeSupport.StoneMaxPierCourses as it was. Derived, not measured in game.
    /// </summary>
    public static float StoneOnCrownFactor => BridgeSupport.StoneStepFactor(1.5f);

    /// <summary>
    /// A floor over a 6 m opening's open bay, between the crowns of the two arches either side. Neither crown is under its
    /// centre: each of its two support points (the crowns' ends) lies a metre along and below it, at an angle, which alone
    /// would lose nearly the horizontal loss. It is carried instead by the game's rule for two support points opposite each
    /// other (SupportGraph.OppositeDegrees): the mean of the two points' worths, each the arch's support less
    /// the vertical loss over the reach from the floor's centre to that arch's origin, two metres along, a metre up and half
    /// a metre across (sqrt 5.25 m, plus SupportGraph.DistanceMargin): StoneStepFactor of that
    /// reach. It keeps more of the arches than the railing over a crown keeps (BridgeSupport.StoneOnArchFactor then
    /// BridgeSupport.StoneRailOnRailFactor), so the open bay leaves BridgeSupport.StoneMaxPierCourses as it was. Derived from
    /// the support rule, read by it over a whole bridge (StoneBridgeTests), not measured in game.
    /// </summary>
    public static float StoneFloorBetweenCrownsFactor => BridgeSupport.StoneStepFactor(Mathf.Sqrt(5.25f));
}
