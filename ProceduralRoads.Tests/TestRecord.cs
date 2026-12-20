namespace ProceduralRoads.Tests;

/// <summary>
/// The record a test passes where the mod takes one and the test sets none up itself: the search the test put on this
/// thread (RoadNetworkGenerator.SearchRules: the pathfinder it set, or one a road it generated is planned with), else the
/// suite's ambient record (RoadRules.Ambient: plain roads, or what the test's class set). The mod never reads this; a test
/// computes the value it hands over here, in one place.
/// </summary>
internal static class TestRecord
{
    /// <summary>The test's set-up record (see <see cref="TestRecord"/>).</summary>
    internal static RoadRules Current => RoadNetworkGenerator.SearchRules ?? RoadRules.Ambient;

    /// <summary><paramref name="rules"/> with the ford styles' odds (RoadRules.WadeWeight, RaiseWeight, SpanWeight), as a test
    /// of a style asks for it.</summary>
    internal static RoadRules Fords(this RoadRules rules, float wade, float raise, float span) =>
        rules with { WadeWeight = wade, RaiseWeight = raise, SpanWeight = span };
}
