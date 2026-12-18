using System;
using ProceduralRoads;
using Valheim.Testing;

namespace ProceduralRoads.Tests;

/// <summary>
/// Turns the earthwork noise and the fill spread off for a test that pins
/// the cross-section's own geometry (a fixed blend margin), until disposed,
/// which puts back the values they had. The noise and spread have their own tests.
/// The fill spread is a setting (RoadRules.FillSpread, read through the suite's config, RoadRules.AmbientForTests);
/// Apply(more) changes more of the config's settings in the same override (the batter, the flat core, ...).
/// </summary>
internal static class PlainEarthworks
{
    internal static StaticOverride Apply(Func<RoadRules, RoadRules>? more = null)
    {
        RoadRules config = RoadRules.Ambient with { FaceNoise = 0f, FillSpread = 0f };
        return StaticOverride.Set(() => RoadRules.AmbientForTests, more != null ? more(config) : config);
    }
}
