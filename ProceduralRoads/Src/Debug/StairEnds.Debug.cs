using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class StairEnds
{
    /// <summary>Every end of every staircase in the network (StairStructures.Runs), each on <paramref name="groundOf"/>'s ground
    /// for its run (offline and in game: <see cref="GroundOf"/>): one line per end, and the counts (an end not verified is
    /// none of ok, miss or gap); beside them the ends with a way off not finished as the rule chose (<see cref="Unfinished"/>,
    /// their lines marked UNFINISHED), counted in <c>unfinished</c> and among <c>ok</c> too.</summary>
    public static (List<(Verdict verdict, string line)> lines, int ok, int miss, int gap, int unverified, int unfinished) AuditAll(Func<StairRun, Func<float, float, float>> groundOf, RoadRules rules)
    {
        // Read on the finished ground: a walker's step there is StairLayout.FinishedStepUp.
        using IDisposable finishedStep = StairLayout.OnTheFinishedGround();
        var lines = new List<(Verdict, string)>();
        int ok = 0, miss = 0, gap = 0, unverified = 0, unfinished = 0;
        foreach (StairRun run in StairStructures.Runs)
            foreach (End e in Read(run, groundOf(run), rules, StairStructures.MetAtEnds(run)))
            {
                string? left = Unfinished(e);
                lines.Add((e.Verdict, Line(e) + (left != null ? " UNFINISHED: " + left : "")));
                if (left != null) unfinished++;
                if (e.Verdict == Verdict.Ok) ok++; else if (e.Verdict == Verdict.Miss) miss++; else if (e.Verdict == Verdict.Gap) gap++; else unverified++;
            }
        return (lines, ok, miss, gap, unverified, unfinished);
    }
}
