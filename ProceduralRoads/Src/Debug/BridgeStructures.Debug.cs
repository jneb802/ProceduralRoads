using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public sealed partial class BridgeStructures
{
    /// <summary>Pieces the plan puts at a crossing (0 for a ford that is not spanned).</summary>
    public static int PiecesAt(RoadCrossing crossing, RoadRules rules) =>
        WorldGenerator.instance == null ? 0 : PiecesOf(crossing, WorldGenerator.instance, WorldGenerator.instance.GetSeed(), rules).Count;

    /// <summary>The railed kit a crossing's kit names, or null for any other kit.</summary>
    public static BridgeLayout.RailedKit? RailedKitOf(Kit? kit) => kit switch
    {
        Kit.WoodRail => BridgeLayout.Rail,
        Kit.WoodBraced => BridgeLayout.Braced,
        _ => null,
    };

    /// <summary>The pieces of one crossing in its kit with nothing missing, the navigation gap filled in: what a player can
    /// repair it to (<see cref="Solve"/>'s plan, unruined).</summary>
    internal static List<StructurePiece> SolveComplete(RoadCrossing crossing, WorldGenerator world, int seed, RoadRules rules) =>
        SolveCompleteIn(KitFor(crossing, world, rules), crossing, world, seed, rules);

    /// <summary>The crossings whose support record was said (<see cref="SaySupport"/>): once each, and once more when a record
    /// said on ground not known (<see cref="SupportCheck.GroundNotKnown"/>, marked <see cref="s_saidOnUnknownGround"/>) is read.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoadCrossing, object> s_saidSupport = new();
    private static readonly object s_saidOnUnknownGround = new();

    /// <summary>
    /// The calibration record of one selected candidate (docs/OWNERS.md, a structure's final support), said once
    /// per crossing to the log, where the offline maps tool and a game log can read it: its kit, the cheap estimate's verdict
    /// and margin, the support rule's reading of the same pieces (or that it was not read), and what the builder did. One line,
    /// <c>[SUPPORT]</c> first. It decides nothing.
    /// </summary>
    internal static string SupportLine(RoadCrossing crossing, SupportCheck check, string response) => System.FormattableString.Invariant(
        $"[SUPPORT] {check.Kit} ({crossing.FromBank.x:F1}, {crossing.FromBank.y:F1}) -> ({crossing.ToBank.x:F1}, {crossing.ToBank.y:F1}): estimate {(check.EstimateFits ? "fits" : "refuses")} ({check.EstimateMargin:F1} {check.EstimateUnit}); ")
        + (check.FullRead
            ? System.FormattableString.Invariant($"full {(check.Holds ? "holds" : "breaks")} {check.Falling} of {check.Pieces} (weakest {check.Weakest:F2} of its least, {check.WeakestPrefab}")
                + (check.Unjudged > 0 ? System.FormattableString.Invariant($"; {check.Unjudged} falling against pieces not read, no verdict") : "") + "); "
            : $"full not read ({check.Unread}); ")
        + (check.FullRead && check.EstimateFits != check.Holds ? (check.EstimateFits ? "estimate optimistic; " : "estimate pessimistic; ") : "")
        + "response " + response;

    /// <summary>Whether <paramref name="crossing"/>'s support record was said already (<see cref="SaySupport"/>).</summary>
    internal static bool SupportSaid(RoadCrossing crossing)
    {
        lock (s_saidSupport) return s_saidSupport.TryGetValue(crossing, out _);
    }

    /// <summary>What a saved kit's record read again says after its response (<see cref="KitAmong"/>).</summary>
    internal const string SavedReadAgain = " (its saved kit read again on the ground as it stands)";

    /// <summary>The crossings whose saved kit's record read again was said (<see cref="SaySupport"/>): once each.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoadCrossing, object> s_saidSavedRead = new();

    /// <summary>Say <see cref="SupportLine"/>, once per crossing; one said while its ground was not known is said again once
    /// its reading is made. A saved kit's reading again (<see cref="SavedReadAgain"/>) is said once more, on its own.</summary>
    static partial void SayTheSupport(RoadCrossing crossing, SupportCheck check, string response, bool readAgain)
    {
        System.Runtime.CompilerServices.ConditionalWeakTable<RoadCrossing, object> table =
            readAgain ? s_saidSavedRead : s_saidSupport;
        lock (table)
        {
            if (table.TryGetValue(crossing, out object? said))
            {
                if (said != s_saidOnUnknownGround || check.GroundNotKnown) return;
                table.Remove(crossing);
            }
            table.Add(crossing, check.GroundNotKnown ? s_saidOnUnknownGround : crossing);
        }
        ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo(SupportLine(crossing, check, response + (readAgain ? SavedReadAgain : "")));
    }
}
