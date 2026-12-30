using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// When the server builds a player's road or tears it up: at once, or once the background islands being built have paused
/// (ManualRoadCommands.OnceIslandsPause), with the world going on for its players meanwhile. What is paid, and how a player is
/// told, is the asker's.
/// </summary>
internal static class PlayerRoadAdmission
{
    internal const string RoadWaits = "Roads are being built elsewhere. Your road is laid as soon as that pauses.";

    /// <summary>Builds a road the server verified, that ends at <paramref name="end"/>; <paramref name="refused"/> where it may not be now, or the wait for the islands ended without it.
    /// <paramref name="meanwhile"/>: told that it waits. <paramref name="first"/>: what comes before it is built, however many frames that takes, and answers whether it is
    /// built then, in the same frame; the islands stay paused until it has, or has failed (refused then).</summary>
    internal static void Build(Vector2 end, Action build, Action<RoadExtensionRefusal> refused, Action<string>? meanwhile = null, Action<Action<bool>>? first = null)
    {
        if (ManualRoads.Busy || RoadNetworkGenerator.IsGenerating) { refused(RoadExtensionMessages.ServerBusy()); return; }
        if (StagedIslands.ManualRoadNonPausableRefusal != null) { refused(RoadExtensionMessages.IslandStaging(end)); return; }
        // Whoever asked waits for an answer, and the frame this runs in is everyone's: what fails refuses the road.
        void Try(Action step)
        {
            try { step(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ManualRoads.LetIslandsGo();
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] A player's road failed as it was built: {ex}");
                refused(RoadExtensionMessages.PathVerificationFailed(end, null));
            }
        }
        void Paused()
        {
            if (first == null) { Try(build); return; }
            ManualRoads.HoldIslands();
            Try(() => first(goes => { ManualRoads.LetIslandsGo(); if (goes) Try(build); }));
        }
        ManualRoadCommands.OnceIslandsPause(_ => meanwhile?.Invoke(RoadWaits), Paused, _ => refused(RoadExtensionMessages.IslandStaging(end)), playersIn: true);
    }

    internal const string UndoWaits = "Roads are being built elsewhere. Your road is torn up as soon as that pauses.";
    internal const string StandingYardBlocksUndo = "You already have Road Supplies standing. Tear them down with a Hoe or Hammer before tearing up your last road.";

    /// <summary>Outcome of restoring a Road Yard, survey stakes, or fallback materials after a player's last road is torn up.</summary>
    internal readonly record struct UndoRestoreOutcome(
        bool YardRestored,
        bool StakesRestored,
        bool MaterialsDropped,
        Vector2? RestoredYardAt = null,
        IReadOnlyList<Vector2>? RestoredMarks = null,
        bool ClearEligible = false);

    /// <summary>Tears a player's last road up for them (PlayerRoadLedger.TryGetEligibleSelfUndo), as an admin's undo would
    /// (ManualRoadCommands.UndoOnceIslandsPause), and answers once through <paramref name="reply"/>; <paramref name="meanwhile"/>: told that it waits.
    /// <paramref name="refund"/>: gives back what it was paid with, and says whether that was anything.</summary>
    internal static void UndoLast(string creatorId, Action<string> meanwhile, Func<PlayerExtensionRecord, bool> refund, Action<bool, string> reply) =>
        UndoLast(creatorId, meanwhile, rec => new UndoRestoreOutcome(false, false, refund(rec)), (ok, msg, _) => reply(ok, msg));

    /// <summary>Full self-undo entry point: refuses cleanly before reverting if restoring the road's Road Yard would exceed one yard per player,
    /// and reports the <see cref="UndoRestoreOutcome"/> alongside the reply message.</summary>
    internal static void UndoLast(
        string creatorId,
        Action<string> meanwhile,
        Func<PlayerExtensionRecord, UndoRestoreOutcome> restore,
        Action<bool, string, UndoRestoreOutcome> reply)
    {
        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled) { reply(false, RoadExtensionMessages.Disabled().Message, new UndoRestoreOutcome(false, false, false, ClearEligible: true)); return; }
        if (RoadLifecycleManager.IsGenerating || ManualRoads.Busy) { reply(false, "Roads are being built right now. Try again in a moment.", default); return; }
        if (!PlayerRoadLedger.TryGetEligibleSelfUndo(creatorId, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), settings.PlayerUndoWindowSeconds, out PlayerExtensionRecord rec, out string refusal))
        {
            reply(false, refusal, new UndoRestoreOutcome(false, false, false, ClearEligible: true));
            return;
        }
        if (rec.UndoSnapshot is { HasYard: true } snap && PlayerRoadLedger.YardOfPlayer(rec.CreatorId, snap.YardCreatorUid) != null)
        {
            reply(false, StandingYardBlocksUndo, default);
            return;
        }
        void TornUp(RevertResult reverted)
        {
            UndoRestoreOutcome outcome = restore(rec);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"[PlayerRoadSync] Player self-undo reverted commit #{reverted.TargetCommitId} ({rec.ExtensionId}) by {creatorId} " +
                $"({rec.LengthMeters:F0} m, yardRestored={outcome.YardRestored}, stakesRestored={outcome.StakesRestored}, materialsDropped={outcome.MaterialsDropped}, v{reverted.ParentVersion} -> v{reverted.PostVersion}).");
            string msg = outcome.YardRestored
                ? string.Format(CultureInfo.InvariantCulture, "Road torn up ({0:F0} m). Your Road Supplies are back with their materials.", rec.LengthMeters)
                : outcome.StakesRestored
                    ? string.Format(CultureInfo.InvariantCulture, "Road torn up ({0:F0} m). Your stakes are back.", rec.LengthMeters)
                    : outcome.MaterialsDropped
                        ? string.Format(CultureInfo.InvariantCulture, "Road torn up ({0:F0} m). Its materials are returned.", rec.LengthMeters)
                        : string.Format(CultureInfo.InvariantCulture, "Road torn up ({0:F0} m).", rec.LengthMeters);
            reply(true, msg, outcome);
        }
        void Failed(Exception ex)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Undo of {rec.ExtensionId} by {creatorId} failed: {ex}");
            reply(false, "The road could not be torn up. Try again in a moment.", default);
        }
        void Gone(Exception ex)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Undo of {rec.ExtensionId} by {creatorId}: the road is gone, but {ex}");
            reply(true, "Your last road is torn up, but something went wrong. Tell an admin.", default);
        }
        try { ManualRoadCommands.UndoOnceIslandsPause(rec.CommitId, force: false, _ => meanwhile(UndoWaits), (_, why) => reply(false, why, default), TornUp, Failed, Gone); }
        catch (Exception ex) when (ManualRoads.IsRefusal(ex)) { reply(false, ex.Message, default); }
    }
}
