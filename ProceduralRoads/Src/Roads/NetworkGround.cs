using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one question every road, staircase, bridge, ford span and viaduct asks of ground, on every path (generation, a
/// manual road, the final check): may the network enter or change it. Two sources answer it, each at its own grain and
/// neither widened to the other's: a location's footprint (<see cref="RoadLocationProtection"/>: every location but those a road is
/// planned between, its targets; a footprint, never its whole zone) and the zones the network goes round
/// (<see cref="NetworkCutoff"/>: what players built or changed and the world explored before the network, whole zones). A
/// road's line asks <see cref="BlocksRoute"/> as it is searched and <see cref="BlocksRoad"/> as it is shaped; a structure's
/// pieces ask <see cref="StructureRefusal"/>. The one owner of the ground the network may enter (docs/OWNERS.md).
/// </summary>
public static class NetworkGround
{
    /// <summary>Whether a searched step or jump from <paramref name="a"/> to <paramref name="b"/> may not be taken: it comes
    /// within <paramref name="clearance"/> of a location's footprint but its targets' (<see cref="RoadLocationProtection.BlocksRoute"/>)
    /// or enters a zone the network goes round (<see cref="NetworkCutoff.AvoidsSegment"/>, a manual road's ends
    /// <paramref name="start"/> and <paramref name="end"/> exempt).</summary>
    internal static bool BlocksRoute(Vector2 a, Vector2 b, float clearance, RoadLocationProtection.Targets locations, Vector2? start, Vector2? end) =>
        RoadLocationProtection.BlocksRoute(a, b, clearance, locations) || NetworkCutoff.AvoidsSegment(a, b, start, end);

    /// <summary><see cref="BlocksRoute(Vector2, Vector2, float, RoadLocationProtection.Targets, Vector2?, Vector2?)"/> for a step
    /// from a point the caller found no location's footprint near (<paramref name="clearOfLocations"/>: no footprint within the
    /// clearance and the step's length of <paramref name="a"/>, <see cref="RoadLocationProtection.NoneWithin"/>), where the
    /// footprints' answer is known to be no: the same answer, the footprints not walked again for each step from it.</summary>
    internal static bool BlocksRoute(Vector2 a, Vector2 b, float clearance, RoadLocationProtection.Targets locations, Vector2? start, Vector2? end,
        bool clearOfLocations) =>
        (!clearOfLocations && RoadLocationProtection.BlocksRoute(a, b, clearance, locations)) || NetworkCutoff.AvoidsSegment(a, b, start, end);

    /// <summary>Whether a stretch of a road's shaped line from <paramref name="a"/> to <paramref name="b"/> may not be laid: it
    /// comes within the road's clearance of a location's footprint as the final check reads it (<see cref="RoadLocationProtection.BlocksRoad"/>,
    /// between <paramref name="start"/> and <paramref name="end"/>) or enters a zone the network goes round
    /// (<see cref="NetworkCutoff.AvoidsSegment"/>).</summary>
    internal static bool BlocksRoad(Vector2 a, Vector2 b, float width, Vector2 start, Vector2 end, RoadLocationProtection.Targets locations) =>
        RoadLocationProtection.BlocksRoad(a, b, width, start, end, locations) || NetworkCutoff.AvoidsSegment(a, b, start, end);

    /// <summary>The refusal of a structure in a location its road does not go to.</summary>
    internal const string InALocation = "in a location its road does not go to";
    /// <summary>The refusal of a structure in a zone the network goes round.</summary>
    internal const string InAvoidedZone = "in a zone the network goes round";

    /// <summary>
    /// Why a structure's <paramref name="pieces"/> may not be laid where they are, with the piece's place in
    /// <paramref name="at"/>; null where they may. A piece in a location its road does not go to, by its body or the ground it
    /// stands on (<see cref="RoadLocationProtection.StructureEnters"/>, <paramref name="own"/> the road's targets), at the
    /// footprint's grain; or a piece whose zones (StructurePlans.HeldZones, its body's) reach a zone the network goes round
    /// (<see cref="NetworkCutoff.Protected"/>, the final check's reader), at the zone's.
    /// A staircase's cuts reach as far as the terrain writer's ground (<see cref="RoadTerrainModifier.StairCutReach"/>),
    /// and ask the same planning zones.
    /// <para>A railing's
    /// or a parapet's piece (StructurePiece.Railing) is not refused for its body or ground in such a location, nor for its body
    /// in a kept zone (it is still laid from a zone the network may write, StructurePlans.HeldZones); each such piece goes in
    /// <paramref name="clips"/> where asked (<see cref="ClipsOf"/>), for the final check to record (<see cref="Clipped"/>, <see cref="Keep"/>). Walking
    /// pieces, supports, step blocks and cuts are judged in full, every caller alike: the lay
    /// (RoadStairRuns.OnKeptGround), a staircase's final check (StairStructures.Refusal) and a crossing's
    /// (RoadNetworkGenerator.InAnotherLocation) read this one answer.</para>
    /// </summary>
    internal static string? StructureRefusal(IEnumerable<StructurePiece> pieces, IEnumerable<RoadLocationProtection.Targets> own, out Vector2 at,
        IEnumerable<Vector3>? cuts = null, List<Clip>? clips = null)
    {
        at = default;
        var all = new List<StructurePiece>(pieces);
        var mine = own as IReadOnlyCollection<RoadLocationProtection.Targets> ?? new List<RoadLocationProtection.Targets>(own);
        if (RoadLocationProtection.StructureEnters(all.Where(p => !p.Railing), mine, out RoadLocationProtection.Footprint hit) is StructurePiece inside)
        {
            at = new Vector2(inside.Position.x, inside.Position.z);
            return FormattableString.Invariant($"{InALocation}: its {inside.Prefab} at ({at.x:F1}, {at.y:F1}), the location at ({hit.Centre.x:F0}, {hit.Centre.y:F0}) r={hit.Radius:F1}");
        }
        if (NetworkCutoff.AvoidsAny)
        {
            var zones = new HashSet<Vector2s>();
            foreach (StructurePiece piece in all)
            {
                zones.Clear();
                StructurePlans.HeldZones(piece, zones);
                if (NetworkCutoff.Protected(zones) is not { Count: > 0 } kept) continue;
                at = new Vector2(piece.Position.x, piece.Position.z);
                return FormattableString.Invariant($"{InAvoidedZone}: its {piece.Prefab} at ({at.x:F1}, {at.y:F1}), zone ({kept[0].x}, {kept[0].y})");
            }
        }
        if (cuts != null && NetworkCutoff.AvoidsAny)
        {
            float reach = RoadTerrainModifier.StairCutReach;
            foreach (Vector3 cut in cuts)
                foreach (float dx in new[] { -reach, reach })
                    foreach (float dz in new[] { -reach, reach })
                    {
                        Vector2s zone = ZoneSystem.GetZone(new Vector3(cut.x + dx, 0f, cut.z + dz));
                        if (!NetworkCutoff.Avoids(zone)) continue;
                        at = new Vector2(cut.x, cut.z);
                        return FormattableString.Invariant($"{InAvoidedZone}: its cut at ({at.x:F1}, {at.y:F1}), zone ({zone.x}, {zone.y})");
                    }
        }
        if (clips != null) ClipsOf(all, mine, clips);
        return null;
    }

    /// <summary>A railing's or a parapet's piece let clip what <see cref="StructureRefusal"/> keeps the rest of its structure out
    /// of: the piece and the one thing it entered, a location's footprint (<see cref="Location"/>) or a kept zone
    /// (<see cref="Zone"/>). A piece entering two footprints, or a footprint and a kept zone, is a clip each.</summary>
    internal readonly struct Clip
    {
        public readonly StructurePiece Piece;
        /// <summary>The footprint of the location it entered; null where it reached a kept zone (<see cref="Zone"/>).</summary>
        public readonly RoadLocationProtection.Footprint? Location;
        /// <summary>The kept zone its body reaches, where <see cref="Location"/> is null.</summary>
        public readonly Vector2s Zone;
        public Clip(StructurePiece piece, RoadLocationProtection.Footprint location) { Piece = piece; Location = location; Zone = default; }
        public Clip(StructurePiece piece, Vector2s zone) { Piece = piece; Location = null; Zone = zone; }

        /// <summary>What it entered, said: "location PREFAB at (x, z) r=R" (the prefab by <paramref name="nameOf"/>, "?" where
        /// it names none) or "kept zone (x, y)".</summary>
        public string Entered(Func<Vector2, string?> nameOf) => Location is RoadLocationProtection.Footprint f
            ? FormattableString.Invariant($"location {nameOf(f.Centre) ?? "?"} at ({f.Centre.x:F1}, {f.Centre.y:F1}) r={f.Radius:F1}")
            : FormattableString.Invariant($"kept zone ({Zone.x}, {Zone.y})");

        /// <summary>Whether <paramref name="o"/> entered the same footprint or zone.</summary>
        public bool SameTarget(in Clip o) => Location is RoadLocationProtection.Footprint f
            ? o.Location is RoadLocationProtection.Footprint g && f.Centre == g.Centre && f.Radius == g.Radius
            : o.Location == null && Zone.x == o.Zone.x && Zone.y == o.Zone.y;
    }

    /// <summary>Every clip of the railing's and parapet's pieces of <paramref name="pieces"/> (<see cref="Clip"/>), into
    /// <paramref name="clips"/>, by the readers <see cref="StructureRefusal"/> judges the rest by: each footprint of a location its
    /// road does not go to (<paramref name="own"/> its targets) a piece enters (RoadLocationProtection.FootprintsEntered), and each
    /// kept zone its body reaches (StructurePlans.BodyZones, NetworkCutoff.Protected). An account for the log, never a verdict.</summary>
    internal static void ClipsOf(IEnumerable<StructurePiece> pieces, IEnumerable<RoadLocationProtection.Targets> own, List<Clip> clips)
    {
        var mine = own as IReadOnlyCollection<RoadLocationProtection.Targets> ?? new List<RoadLocationProtection.Targets>(own);
        var entered = new List<RoadLocationProtection.Footprint>();
        var zones = new HashSet<Vector2s>();
        foreach (StructurePiece piece in pieces)
        {
            if (!piece.Railing) continue;
            entered.Clear();
            RoadLocationProtection.FootprintsEntered(piece, mine, entered);
            foreach (RoadLocationProtection.Footprint f in entered) clips.Add(new Clip(piece, f));
            if (!NetworkCutoff.AvoidsAny) continue;
            zones.Clear();
            StructurePlans.BodyZones(piece, zones);
            if (NetworkCutoff.Protected(zones) is not { Count: > 0 } kept) continue;
            var sorted = new List<Vector2s>(kept);
            sorted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            foreach (Vector2s zone in sorted) clips.Add(new Clip(piece, zone));
        }
    }

    // ---------------------------------------------------------------- the record of clips

    /// <summary>A structure's clips as its road's final check passed it (<see cref="Clip"/>), by its name (<see cref="ClipName(StairRun)"/>,
    /// <see cref="ClipName(RoadCrossing)"/>): a bridge's of the pieces its kit and wear lay, a staircase's as its kit dresses it.
    /// Carried on its road's written footprint (RoadNetworkGenerator.ManualAppend.Clipped), kept only as that road is stored
    /// (<see cref="Keep"/>): a road refused after its structure passed, or a retry refused at the same ends, records nothing.</summary>
    internal readonly struct Clipped
    {
        public readonly string Structure;
        public readonly List<Clip> Clips;
        public Clipped(string structure, List<Clip> clips) { Structure = structure; Clips = clips; }
    }

    /// <summary>A crossing's clips by the kit and wear it may be laid in (BridgeStructures.EveryLayItMay): the final check reads
    /// every one for its verdict (RoadNetworkGenerator.InAnotherLocation), the record keeps the one its kit lays
    /// (<see cref="ClipsLaid"/>, read where its kit is, RoadNetworkGenerator.WithNoKit).</summary>
    internal readonly struct KitClips
    {
        public readonly BridgeStructures.Kit Kit;
        public readonly bool Weathered;
        public readonly List<Clip> Clips;
        public KitClips(BridgeStructures.Kit kit, bool weathered, List<Clip> clips) { Kit = kit; Weathered = weathered; Clips = clips; }
    }

    /// <summary>The clips of the lay <paramref name="kit"/> and <paramref name="weathered"/> give (BridgeStructures.Solve's
    /// choice) among <paramref name="lays"/>; none where no kit is laid or that lay was not read.</summary>
    internal static List<Clip> ClipsLaid(IReadOnlyList<KitClips> lays, BridgeStructures.Kit? kit, bool weathered)
    {
        foreach (KitClips lay in lays)
            if (kit is BridgeStructures.Kit k && lay.Kit == k && lay.Weathered == weathered) return lay.Clips;
        return new List<Clip>();
    }

    /// <summary>Each stored road's structures' clips (<see cref="Keep"/>), by the structure's name.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<Clip>> s_clipped = new(StringComparer.Ordinal);

    /// <summary>A road stored: its structures' clips as its final check passed them (<paramref name="clipped"/>, its written
    /// footprint's) kept for the log (<see cref="ClipLines"/>); a structure with none keeps none.</summary>
    internal static void Keep(IEnumerable<Clipped> clipped)
    {
        foreach (Clipped c in clipped)
            if (c.Clips.Count > 0) s_clipped[c.Structure] = c.Clips;
    }

    /// <summary>The tag of a clip's log line (<see cref="ClipLines"/>).</summary>
    internal const string ClipTag = "[DRESSCLIP]";

    /// <summary>A staircase's name in a clip's record and log line.</summary>
    internal static string ClipName(StairRun run) => FormattableString.Invariant(
        $"staircase ({run.From.x:F1}, {run.From.y:F1}) -> ({run.To.x:F1}, {run.To.y:F1})");

    /// <summary>A crossing's structure's name in a clip's record and log line.</summary>
    internal static string ClipName(RoadCrossing crossing) => FormattableString.Invariant(
        $"{(crossing.Kind == CrossingKind.Ford ? "ford span" : "bridge or viaduct")} ({crossing.FromBank.x:F1}, {crossing.FromBank.y:F1}) -> ({crossing.ToBank.x:F1}, {crossing.ToBank.y:F1})");

    /// <summary>The kept clips of the structures the network built (<paramref name="built"/>, their names): one line for each
    /// distinct clip, a piece and what it entered (<see cref="Clip.Entered"/>, a location's prefab by <paramref name="nameOf"/>),
    /// in a stable order, then the totals (how many structures, how many clips, of them in a location and in a kept zone). A
    /// railing post two staircases met end to end both dress stands once (StairRailing.LeaveShared): said once.</summary>
    internal static List<string> ClipLines(IEnumerable<string> built, Func<Vector2, string?> nameOf)
    {
        var names = new List<string>(new HashSet<string>(built, StringComparer.Ordinal));
        names.Sort(StringComparer.Ordinal);
        var lines = new List<string>();
        var said = new HashSet<string>(StringComparer.Ordinal);
        var posts = new List<(string structure, Clip clip)>();
        int structures = 0, inLocation = 0, inZone = 0;
        foreach (string name in names)
        {
            if (!s_clipped.TryGetValue(name, out List<Clip>? clips)) continue;
            int before = lines.Count;
            foreach (Clip clip in clips)
            {
                if (clip.Piece.Kind == StructurePieceKind.Post
                    && posts.Exists(p => p.structure != name && p.clip.SameTarget(clip) && StairRailing.OnePost(p.clip.Piece, clip.Piece))) continue;
                Vector3 p = clip.Piece.Position;
                string line = FormattableString.Invariant(
                    $"{ClipTag} {name}: its {clip.Piece.Prefab} at ({p.x:F1}, {p.z:F1}, {p.y:F1}) in {clip.Entered(nameOf)}");
                if (!said.Add(line)) continue;
                lines.Add(line);
                if (clip.Piece.Kind == StructurePieceKind.Post) posts.Add((name, clip));
                if (clip.Location != null) inLocation++; else inZone++;
            }
            if (lines.Count > before) structures++;
        }
        lines.Add(FormattableString.Invariant(
            $"{ClipTag} structures built with a railing or parapet clipping a location or a kept zone: {structures}; clips: {inLocation + inZone} ({inLocation} in a location, {inZone} in a kept zone)"));
        return lines;
    }

    /// <summary>Forgets every record (<see cref="Keep"/>): a generation starts.</summary>
    internal static void ForgetClips() => s_clipped.Clear();
}
