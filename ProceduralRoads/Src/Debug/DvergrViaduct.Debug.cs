using UnityEngine;

namespace ProceduralRoads;

public static partial class DvergrViaduct
{
    /// <summary>A pier over the ceiling on its mound (<see cref="Mounds"/>) is within the estimate: the margin is the natural
    /// ground's, the mound makes it up.</summary>
    static partial void SayTheCalibration(RoadCrossing crossing, WorldGenerator world, bool ruin, RoadRules rules,
        ViaductSupport.Grounding grounding, Layout layout, HoldReport report, bool refused)
    {
        if (ruin != StructureWear.Enabled(rules) || BridgeStructures.SupportSaid(crossing)) return;
        BridgeStructures.SaySupport(crossing, BridgeStructures.Read(BridgeStructures.Kit.DvergrViaduct,
            TallestPier(crossing, world, rules) <= PierCeiling || Mounds(crossing, world, rules).Count > 0,
            PierCeiling - TallestPier(crossing, world, rules), "m under the pier ceiling", ViaductSupport.Of(grounding, layout.Pieces)),
            refused ? "refused" : report.IronAlongs.Count > 0 || report.Dropped.Count > 0 ? "built, iron or ornaments taken" : "built");
    }

    /// <summary>The viaducts whose change was said (<see cref="SayTheChange"/>), whole or ruined: once each a generation.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Vector2, Vector2, bool), byte> s_said = new();
    static partial void ForgetTheSaid() => s_said.Clear();

    static partial void ForgetTheSaidOf(System.Collections.Generic.IEnumerable<(Vector2 from, Vector2 to)> crossings)
    {
        foreach (var (from, to) in crossings)
            foreach (bool ruin in new[] { false, true }) s_said.TryRemove((from, to, ruin), out _);
    }

    /// <summary>What the support rule changed: iron, pieces left out, or the viaduct refused for a piece that carries the deck under the margin.</summary>
    static partial void SayTheChange(RoadCrossing crossing, bool ruin, HoldReport report)
    {
        if (report.IronAlongs.Count == 0 && report.Dropped.Count == 0 && report.Unheld.Count == 0 && report.OffTheRoad.Count == 0
            && report.Rocks.Count == 0) return;
        if (!s_said.TryAdd((crossing.FromBank, crossing.ToBank, ruin), 0)) return;
        DevBuild.Say("solved: " + HoldLine(crossing, ruin) + (report.Unheld.Count > 0 ? NothingLaid(report) : "") + WhatTheRuleChanged(report));
    }
}
